// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace NekoDrop;

/// <summary>The connection to NekoDropService (\\.\pipe\nekodrop), kept up for the app's lifetime.</summary>
public sealed class ServiceLink : IDisposable
{
    readonly CancellationTokenSource _cts = new();
    sealed record Command(string Line, TaskCompletionSource<bool>? Written);
    volatile ChannelWriter<Command>? _outbox;
    int _started;

    /// <summary>Raised on the thread pool for every "state" event.</summary>
    public event Action<JsonObject>? State;
    public event Action<bool>? Connected;
    /// <summary>Answers to commands (e.g. wifi-connect) and other non-state events.</summary>
    public event Action<JsonObject>? Reply;
    volatile JsonObject? _last;
    volatile JsonObject? _currentState;
    public JsonObject? Last => _last;
    /// <summary>The latest state from the current pipe, cleared when it disconnects.</summary>
    public JsonObject? CurrentState => _currentState;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0) _ = Task.Run(Loop);
    }

    async Task Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", "nekodrop", PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(3000, _cts.Token);
                using var session = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                var queue = Channel.CreateBounded<Command>(new BoundedChannelOptions(64) { SingleReader = true });
                var sender = WriteCommands(pipe, queue, session.Token);
                _outbox = queue.Writer;
                try
                {
                    Connected?.Invoke(true);
                    while (await reader.ReadLineAsync(session.Token) is string line)
                    {
                        if (JsonNode.Parse(line) is not JsonObject o) continue;
                        if ((string?)o["event"] == "state")
                        {
                            _last = o;
                            _currentState = o;
                            State?.Invoke(o);
                        }
                        else Reply?.Invoke(o);
                    }
                }
                finally
                {
                    _outbox = null;
                    _currentState = null;
                    queue.Writer.TryComplete();
                    session.Cancel();
                    await sender;
                }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested) { break; }
            catch (Exception) { }
            Connected?.Invoke(false);
            try { await Task.Delay(2000, _cts.Token); } catch (OperationCanceledException) { break; }
        }
    }

    static async Task WriteCommands(NamedPipeClientStream pipe, Channel<Command> queue, CancellationToken token)
    {
        Command? current = null;
        try
        {
            await foreach (var command in queue.Reader.ReadAllAsync(token))
            {
                current = command;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var bytes = Encoding.UTF8.GetBytes(command.Line + "\n");
                await pipe.WriteAsync(bytes.AsMemory(), timeout.Token);
                command.Written?.TrySetResult(true);
                current = null;
            }
        }
        catch (IOException) { }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            queue.Writer.TryComplete();
            current?.Written?.TrySetResult(false);
            while (queue.Reader.TryRead(out var pending)) pending.Written?.TrySetResult(false);
            // A timed-out write can leave a partial JSON line. Reconnect with a fresh
            // queue and interrupt the read on this connection as well.
            pipe.Dispose();
        }
    }

    bool TrySend(JsonObject command, TaskCompletionSource<bool>? written = null) =>
        !_cts.IsCancellationRequested && _outbox is { } writer &&
        writer.TryWrite(new Command(command.ToJsonString(), written));

    public void Send(JsonObject command) => TrySend(command);

    public void Wake(bool retry = false, bool fromBle = false) =>
        Send(new JsonObject { ["do"] = "wake", ["retry"] = retry, ["fromBle"] = fromBle });
    public void Touch() => Send(new JsonObject { ["do"] = "touch" });
    public void TransferDone() => Send(new JsonObject { ["do"] = "transfer-done" });
    public void RequestStatus() => Send(new JsonObject { ["do"] = "status" });
    /// <summary>True once the complete mode command was written to the current pipe.</summary>
    public Task<bool> SetModeAsync(string mode)
    {
        var written = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return TrySend(new JsonObject { ["do"] = "mode", ["mode"] = mode }, written)
            ? written.Task : Task.FromResult(false);
    }
    public void SetFastUnlock(bool on) => Send(new JsonObject { ["do"] = "fast-unlock", ["on"] = on });
    public void SetCoexPlan(bool on) => Send(new JsonObject { ["do"] = "coex-plan", ["on"] = on });
    public void SetPanelVisible(bool visible) => Send(new JsonObject { ["do"] = "panel-visible", ["on"] = visible });
    public void SetHighThroughput(bool on) => Send(new JsonObject { ["do"] = "high-throughput", ["on"] = on });
    public void SetDataPlaneAccel(bool on) => Send(new JsonObject { ["do"] = "data-plane-accel", ["on"] = on });
    public void SetStationWifi6(bool on) => Send(new JsonObject { ["do"] = "station-wifi6", ["on"] = on });
    public void SetKeepWindowsMac(bool on) => Send(new JsonObject { ["do"] = "keep-windows-mac", ["on"] = on });
    public void SetQuickReleaseOnDemand(bool on) => Send(new JsonObject { ["do"] = "quick-release-ondemand", ["on"] = on });
    public void SetIdleSeconds(int seconds) => Send(new JsonObject { ["do"] = "idle-seconds", ["seconds"] = seconds });
    /// <summary>Asks for the card list and models (answered with a "cards" event).</summary>
    public void RequestCards() => Send(new JsonObject { ["do"] = "cards" });
    /// <summary>Runs `hardwareId` as `model`; "" and "" go back to automatic.</summary>
    public void SetManualCard(string hardwareId, string model) =>
        Send(new JsonObject { ["do"] = "card-manual", ["hw"] = hardwareId, ["model"] = model });

    public void Dispose() => _cts.Cancel();
}
