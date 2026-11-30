// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop.Service;

static class ModeTransitionSelfTest
{
    public static List<string> Run()
    {
        var failures = new List<string>();
        void Check(bool ok, string why) { if (!ok) failures.Add("mode transition: " + why); }

        var profile = CardCatalog.MatchActive(@"PCI\VEN_14C3&DEV_7925")!;
        var native = new Card.Info(@"PCI\MT7925\A", profile.HardwareId, "mtkwl6ex", @"C:\Windows\INF\oem42.inf",
                                   profile, "OEM", Started: true);
        bool Returned(Card.Info? observed) => Card.VendorDriverStarted(observed, native.InstanceId, "oem42.inf");
        Check(Returned(native), "the original OEM driver started on the selected PCI instance");
        Check(!Returned(native with { InstanceId = @"PCI\MT7925\B" }), "a different card is not proof of hand-back");
        Check(!Returned(native with { InfPath = "oem99.inf" }), "the requested INF has to be active");
        Check(!Returned(native with { Started = false }) && !Returned(native with { Problem = 10 }),
              "a successful SetupAPI return alone does not establish a started device");
        Check(!Returned(null) && !Returned(native with { Service = profile.ProxyService }),
              "a missing card or the proxy must keep hand-back pending");

        var off = Supervisor.RadioState.Off;
        Check(Supervisor.CanSkipModeStop(false, false, true, off, true), "idle native Off/OnDemand is immediate");
        Check(!Supervisor.CanSkipModeStop(false, false, false, off, true), "unknown custody must retry");
        Check(!Supervisor.CanSkipModeStop(false, false, true, off, false), "a remaining radio must be stopped");
        Check(!Supervisor.CanSkipModeStop(true, true, true, off, true), "a new start supersedes an earlier stop");
        Check(Supervisor.CanSkipModeStop(false, true, false, Supervisor.RadioState.On, false),
              "another request for the same in-progress hand-back is coalesced");

        // Simulate a PnP call that outlives its caller's timeout. Never touch a real device.
        var binds = new CardBindings();
        using var finish = new ManualResetEventSlim();
        int calls = 0;
        binds.Run("pci", "proxy.inf", TimeSpan.Zero, () => { Interlocked.Increment(ref calls); finish.Wait(); });
        var pending = binds.Pending("PCI");
        try
        {
            binds.Run("PCI", "PROXY.INF", TimeSpan.Zero, () => Interlocked.Increment(ref calls));
            try
            {
                binds.Run("PCI", "native.inf", TimeSpan.Zero, () => Interlocked.Increment(ref calls));
                Check(false, "opposite bind should wait for the OS operation");
            }
            catch (CardBindException) { }
            Check(pending is not null && ReferenceEquals(pending, binds.Pending("pci")), "one outstanding physical bind");
        }
        finally { finish.Set(); pending?.GetAwaiter().GetResult(); }
        binds.Run("pci", "native.inf", TimeSpan.FromSeconds(3), () => Interlocked.Increment(ref calls));
        Check(calls == 2 && binds.Pending("pci") is null, "native bind can run after the previous operation ends");
        return failures;
    }
}
