// SPDX-License-Identifier: GPL-2.0-only
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NekoDrop.FlClashLink;

// An explicit controller is used with Clash Verge or a standalone core. In its
// absence the watcher follows the installed FlClash configuration as before.
sealed record ControllerSettings(int Port, string CorePath, string ProtectedSecret)
{
    internal static ControllerSettings? Load(string directory)
    {
        string file = Path.Combine(directory, "controller.json");
        if (!File.Exists(file)) return null;
        var settings = JsonSerializer.Deserialize<ControllerSettings>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("Missing controller settings.");
        if (settings.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(settings.CorePath) ||
            !Path.IsPathFullyQualified(settings.CorePath) || settings.CorePath.StartsWith(@"\\") ||
            !Path.GetExtension(settings.CorePath).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(settings.ProtectedSecret))
            throw new InvalidDataException("Invalid controller port, core path, or secret.");
        return settings with { CorePath = Path.GetFullPath(settings.CorePath) };
    }

    internal string Secret()
    {
        byte[] clear = ProtectedData.Unprotect(Convert.FromBase64String(ProtectedSecret), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    internal string LeaseFileName()
    {
        var id = SHA256.HashData(Encoding.UTF8.GetBytes($"{Port}|{CorePath.ToUpperInvariant()}"));
        return $"lease-{Convert.ToHexString(id)}.json";
    }
}
