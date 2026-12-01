// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoDrop;

/// <summary>
/// An experimental IPv4 LAN protocol that runs out of process: a Python worker
/// beside nekodrop speaking JSON lines (peer, asked, incoming, stored, lost,
/// send) on stdout and taking look/answer/cancel/send/quit on stdin.
/// </summary>
public abstract class BridgeEngine : IDisposable
{
    readonly object _gate = new();
    Process? _worker;
    bool _look;
    string _address = "", _name = "", _folder = "";
    public event Action<JsonObject>? Event;
    public event Action<string>? Log;

    protected abstract string Label { get; }
    protected abstract string Folder { get; }
    protected abstract string Script { get; }
    /// <summary>Raised when the worker goes away, so its requests and sends end.</summary>
    public abstract string StoppedEvent { get; }
    protected abstract bool Enabled(Settings settings);
    protected virtual IEnumerable<string> ExtraArgs(int prefix) => [];
    protected virtual void Configure(ProcessStartInfo start) { }

    // Hyper-V, WSL and VM switches are Ethernet too and a phone is never
    // behind one: skip them, as MtaEngine.PickLocalIpv4 does (#146).
    static bool IsVirtualAdapter(string description) =>
        description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
        description.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
        description.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase) ||
        description.Contains("WSL", StringComparison.OrdinalIgnoreCase);

    static (string Address, int Prefix)? Address()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                    (n.Name == "nekodrop" || n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet) &&
                    !IsVirtualAdapter(n.Description))
                .Select(n => (Name: n.Name, Props: n.GetIPProperties()))
                .Where(n => n.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                                                             !g.Address.Equals(System.Net.IPAddress.Any)))
                .OrderBy(n => n.Name == "nekodrop" ? 0 : 1)
                .SelectMany(n => n.Props.UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Where(a => { byte[] b = a.Address.GetAddressBytes(); return b[0] > 0 && b[0] < 224 &&
                    b[0] != 127 && !(b[0] == 169 && b[1] == 254); })
                .Select(a => ((string Address, int Prefix)?)(a.Address.ToString(), a.PrefixLength is > 0 and <= 32 ? a.PrefixLength : 24))
                .FirstOrDefault();
        }
        catch (NetworkInformationException) { return null; }
    }

    public void Apply(Settings settings)
    {
        lock (_gate)
        {
            var found = Enabled(settings) ? Address() : null;
            string? address = found?.Address;
            if (address is not null && _worker is { HasExited: false } && _address == address &&
                _name == settings.DeviceName && _folder == settings.SaveFolder) return;
            Stop();
            if (found is not { } here) return;
            string root = AppContext.BaseDirectory;
            string python = Path.Combine(root, "python", "python.exe");
            string script = Path.Combine(root, Folder, Script);
            if (!File.Exists(python) || !File.Exists(script))
            { Log?.Invoke($"{Label} is unavailable in this build."); return; }
            var start = new ProcessStartInfo(python)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            // -X utf8: the pipes are UTF-8 on both ends. Without it Python used the
            // ANSI code page, so a Chinese device name reached the radar as GBK
            // read as UTF-8 (#208), and a non-ASCII path sent in was misread.
            // PYTHONIOENCODING would not do: -I ignores PYTHON* variables.
            foreach (var arg in new[] { "-I", "-X", "utf8", "-u", script, "--address", here.Address, "--name", settings.DeviceName, "--folder", settings.SaveFolder }
                                .Concat(ExtraArgs(here.Prefix)))
                start.ArgumentList.Add(arg);
            Configure(start);
            try
            {
                var worker = Process.Start(start);
                if (worker is null) return;
                _worker = worker;
                (_address, _name, _folder) = (here.Address, settings.DeviceName, settings.SaveFolder);
                worker.OutputDataReceived += (_, e) =>
                {
                    if (!ReferenceEquals(_worker, worker) || e.Data is null) return;
                    try { if (JsonNode.Parse(e.Data) is JsonObject o) Event?.Invoke(o); }
                    catch (JsonException) { }
                };
                worker.ErrorDataReceived += (_, e) => { if (e.Data is not null) Log?.Invoke(e.Data); };
                worker.EnableRaisingEvents = true;
                worker.Exited += (_, _) =>
                {
                    if (ReferenceEquals(_worker, worker)) Event?.Invoke(new JsonObject { ["event"] = StoppedEvent });
                };
                worker.BeginOutputReadLine();
                worker.BeginErrorReadLine();
                Write(new JsonObject { ["do"] = "look", ["on"] = _look });
            }
            catch (Exception e) { Log?.Invoke($"{Label} start: " + e.GetType().Name); Stop(); }
        }
    }

    bool Write(JsonObject command)
    {
        try
        {
            if (_worker is not { HasExited: false } worker) return false;
            worker.StandardInput.WriteLine(command.ToJsonString());
            worker.StandardInput.Flush();
            return true;
        }
        catch (IOException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public void Look(bool on) { lock (_gate) { _look = on; Write(new() { ["do"] = "look", ["on"] = on }); } }
    public void Answer(string id, bool accept) { lock (_gate) Write(new() { ["do"] = "answer", ["id"] = id, ["accept"] = accept }); }
    public void Cancel(string id) { lock (_gate) Write(new() { ["do"] = "cancel", ["id"] = id }); }
    public void SendFiles(string id, string peer, IEnumerable<string> files)
    {
        lock (_gate)
            if (!Write(new() { ["do"] = "send", ["id"] = id, ["peer"] = peer,
                              ["files"] = new JsonArray(files.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()) }))
                Event?.Invoke(new() { ["event"] = "send", ["id"] = id, ["state"] = "failed", ["reason"] = Label });
    }

    void Stop()
    {
        if (_worker is not { } p) return;
        Write(new() { ["do"] = "quit" });
        _worker = null;
        try { if (!p.WaitForExit(1000)) p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        finally { p.Dispose(); }
        Event?.Invoke(new() { ["event"] = StoppedEvent });
    }

    public void Dispose() { lock (_gate) Stop(); }
}

/// <summary>Experimental Android Quick Share on the LAN (quickshare-cli worker).</summary>
public sealed class QuickShareEngine : BridgeEngine
{
    public const string Protocol = "quickshare";
    public static bool IsPeer(string id) => id.StartsWith("qs:", StringComparison.Ordinal);
    public static bool IsRequest(string id) => id.StartsWith("qr:", StringComparison.Ordinal);
    protected override string Label => "Quick Share";
    protected override string Folder => "quickshare";
    protected override string Script => "quickshare-bridge.py";
    public override string StoppedEvent => "qs-stopped";
    protected override bool Enabled(Settings settings) => settings.QuickShareOn;
}

/// <summary>
/// Experimental Huawei Share on the LAN, on anDrop's Huawei runtime (GPL-3.0,
/// https://github.com/TakeruF/androp) adapted to Windows in its own worker.
/// </summary>
public sealed class HuaweiShareEngine : BridgeEngine
{
    public const string Protocol = "huawei";
    public static bool IsPeer(string id) => id.StartsWith("hw:", StringComparison.Ordinal);
    public static bool IsRequest(string id) => id.StartsWith("hr:", StringComparison.Ordinal);
    protected override string Label => "Huawei Share";
    protected override string Folder => "huaweishare";
    protected override string Script => "huaweishare-bridge.py";
    public override string StoppedEvent => "hw-stopped";
    protected override bool Enabled(Settings settings) => settings.HuaweiShareOn;
    protected override IEnumerable<string> ExtraArgs(int prefix) => ["--prefix", prefix.ToString()];
    protected override void Configure(ProcessStartInfo start) =>
        start.Environment["NEKODROP_LANG"] = L.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
}
