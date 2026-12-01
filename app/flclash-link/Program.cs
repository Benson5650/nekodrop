// SPDX-License-Identifier: GPL-2.0-only
using System.Security.Principal;

namespace NekoDrop.FlClashLink;

internal static class Program
{
    static async Task<int> Main(string[] args)
    {
        string name = @"Local\NekoDrop.FlClashLink." + WindowsIdentity.GetCurrent().User!.Value;
        if (args is ["--stop"])
        {
            if (EventWaitHandle.TryOpenExisting(name + ".stop", out var signal))
                using (signal) signal.Set();
            return 0;
        }
        if (args.Length != 0) return 2;
        using var single = new Mutex(false, name, out bool first);
        if (!first) return 0;
        using var quit = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".stop");
        using var lifetime = new CancellationTokenSource();
        var directory = LinkStore.DefaultDirectory;
        ControllerSettings? settings;
        try { settings = ControllerSettings.Load(directory); }
        catch (Exception ex)
        {
            new LinkStore(directory).Status("waiting", detail: ex.GetType().Name);
            return 1;
        }
        var quitting = ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => lifetime.Cancel(), null,
            Timeout.Infinite, true);
        var store = new LinkStore(directory, settings?.LeaseFileName() ?? "lease.json");
        using var link = new EgressLink(store, settings);
        using var monitor = new StationMonitor();
        var receive = monitor.ReadStates(lifetime.Token);
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                try
                {
                    var tap = monitor.Read();
                    if (tap.Known)
                    {
                        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                        request.CancelAfter(TimeSpan.FromSeconds(4));
                        await link.Reconcile(tap.Id, tap.Alias, request.Token);
                    }
                }
                catch (Exception ex) when (!lifetime.IsCancellationRequested)
                {
                    // Persist no controller bodies, addresses, profile data or credentials.
                    store.Status("waiting", detail: ex.GetType().Name);
                }
                await monitor.Wait(lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            lifetime.Cancel();
            quitting.Unregister(null);
            try { await receive; }
            catch (OperationCanceledException) { }
        }
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await link.Reconcile(null, null, deadline.Token);
            return 0;
        }
        catch (Exception ex)
        {
            store.Status("waiting", detail: ex.GetType().Name);
            return 1;
        }
    }
}
