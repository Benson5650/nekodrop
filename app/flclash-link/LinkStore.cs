// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json;

namespace NekoDrop.FlClashLink;

sealed record Lease(string Previous, string Applied, string? CorePath = null);
sealed record LinkStatus(string Phase, string? InterfaceName, Guid? StationId, string? Detail);

sealed class LinkStore(string directory, string leaseFileName = "lease.json", string statusFileName = "status.json")
{
    internal static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "nekodrop", "flclash-link");
    readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);
    LinkStatus? _last;
    string LeaseFile => Path.Combine(directory, leaseFileName);

    internal Lease? ReadLease()
    {
        if (!File.Exists(LeaseFile)) return null;
        return JsonSerializer.Deserialize<Lease>(File.ReadAllText(LeaseFile), _options)
            ?? throw new InvalidDataException("Invalid lease");
    }

    internal void SaveLease(Lease? lease)
    {
        if (lease is null) File.Delete(LeaseFile);
        else Write(LeaseFile, lease);
    }

    internal void Status(string phase, string? name = null, Guid? id = null, string? detail = null)
    {
        var next = new LinkStatus(phase, name, id, detail);
        if (_last == next) return;
        Write(Path.Combine(directory, statusFileName), new { next.Phase, next.InterfaceName, next.StationId,
            next.Detail, utc = DateTimeOffset.UtcNow });
        _last = next;
    }

    void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(directory);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, _options));
        File.Move(tmp, path, true);
    }
}
