// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;

namespace NekoDrop.Service;

/// <summary>Coalesces repeated BLE advertisements after AirDrop hands back the card.</summary>
internal sealed class PassiveWakeGate
{
    // The client forwards at most one advertisement per 15 seconds.
    static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(30);
    static readonly TimeSpan QuickReleaseCooldown = TimeSpan.FromSeconds(15);
    long? _lastSignal, _quickHandBack;
    bool _waitingForQuiet;

    public bool Observe(long now, bool recovering)
    {
        var wasQuiet = _lastSignal is not long last || Stopwatch.GetElapsedTime(last, now) >= QuietPeriod;
        _lastSignal = now;
        // Advertisements first seen during hand-back can also continue after recovery.
        if (recovering)
        {
            _waitingForQuiet = true;
            return false;
        }
        if ((_quickHandBack is long returned && Stopwatch.GetElapsedTime(returned, now) < QuickReleaseCooldown) ||
            (_waitingForQuiet && !wasQuiet)) return false;
        _waitingForQuiet = false;
        return true;
    }

    public void BeginHandBack(long now, bool quick)
    {
        _waitingForQuiet = _lastSignal is long last && Stopwatch.GetElapsedTime(last, now) < QuietPeriod;
        _quickHandBack = quick ? now : null;
    }
}
