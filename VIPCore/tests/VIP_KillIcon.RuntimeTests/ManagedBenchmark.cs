using System.Diagnostics;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VIP_KillIcon;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

internal static class ManagedBenchmark
{
    private const int Warmup = 20_000, Samples = 100_000, Series = 7;

    public static void Run()
    {
        Console.WriteLine("scenario,series,n,mean_ns,median_ns,p95_ns,p99_ns,bytes_per_op,api_calls,victim_reads,catalog_reads,commands");
        var api = new ReloadApi();
        var icons = KillIcon.Icons.Keys.ToArray();
        api.SetGroup("VIP", JsonSerializer.Serialize(icons));
        api.SetGroup("Premium", """["ak47"]""");
        PluginCapability<IVipCoreApi>.Provider = () => api;
        var plugin = new VipKillIcon();
        plugin.OnAllPluginsLoaded(true);
        var dispatch = (Func<EventPlayerDeath, GameEventInfo, HookResult>)plugin.Hook!;
        var info = new GameEventInfo();

        Measure("clock", _ => { }, api);
        Kill("ordinary", new(1) { Vip = false });
        Kill("no-feature", new(1) { HasFeature = false });
        Kill("standard", new(1), "");
        Kill("first", new(1), icons[0]);
        Kill("last", new(1), icons[^1]);
        Kill("last-json-cookie", new(1), JsonSerializer.SerializeToElement(icons[^1]));
        Kill("forbidden", new(1) { Group = "Premium" }, icons[^1]);
        var player = new CCSPlayerController(1);
        Kill("suicide", player, icons[^1], player);
        api.Cookies[1] = icons[^1];
        var victim = new CCSPlayerController(2, 2);
        var death = new EventPlayerDeath(player, victim);
        var missing = new EventPlayerDeath(player, null);
        Measure("missing-victim", _ => dispatch(missing, info), api, [missing]);
        Measure("group-change", i =>
        {
            player.Group = (i & 1) == 0 ? "VIP" : "Premium";
            dispatch(death, info);
        }, api, [death]);
        foreach (int count in new[] { 24, 64 })
        {
            var events = new EventPlayerDeath[count];
            for (int i = 0; i < count; i++)
            {
                var attacker = new CCSPlayerController(i, (ulong)i + 100)
                {
                    Vip = i % 4 != 0, HasFeature = i % 4 != 1,
                    Group = i % 3 == 0 ? "Premium" : "VIP"
                };
                api.Cookies[attacker.SteamID] = i % 4 == 2 ? "" : "ak47";
                events[i] = new EventPlayerDeath(attacker, victim);
            }
            Measure($"mixed-{count}", i => dispatch(events[i % count], info), api, events);
        }

        player.Group = "VIP";
        api.Cookies[1] = icons[^1];
        Measure("cold-catalog", _ => dispatch(death, info), api, [death], beforeEach: api.NotifyReload);
        Measure("menu-open-select", _ =>
        {
            api.Active!.OnSelectItem(player, FeatureState.Enabled);
            api.Menu!.Click(1, player);
        }, api);
        plugin.Unload(true);

        foreach (int count in new[] { 0, 12, 24, 64 })
        {
            Utilities.Players = Enumerable.Range(0, count).Select(i => new CCSPlayerController(i, (ulong)i)).ToArray();
            VipKillIcon? current = null;
            Measure($"registration-{count}", _ =>
            {
                current = new VipKillIcon();
                current.OnAllPluginsLoaded(true);
            }, api, afterEach: () => current!.Unload(true));
        }

        void Kill(string name, CCSPlayerController attacker, object? cookie = null, CCSPlayerController? target = null)
        {
            if (cookie != null) api.Cookies[attacker.SteamID] = cookie;
            var ev = new EventPlayerDeath(attacker, target ?? new CCSPlayerController(2, 2));
            Measure(name, _ => dispatch(ev, info), api, [ev]);
        }
    }

    private static void Measure(string name, Action<int> action, TestApi api, EventPlayerDeath[]? events = null,
        Action? beforeEach = null, Action? afterEach = null)
    {
        for (int i = 0; i < Warmup; i++)
        {
            beforeEach?.Invoke();
            action(i);
            afterEach?.Invoke();
        }
        var times = new long[Samples];
        double nsPerTick = 1e9 / Stopwatch.Frequency;
        for (int run = 1; run <= Series; run++)
        {
            int calls = api.ApiCalls, catalogs = api.CatalogReads, commands = Server.Commands;
            int victims = events?.Sum(e => e.VictimReads) ?? 0;
            long bytes = 0;
            for (int i = 0; i < Samples; i++)
            {
                beforeEach?.Invoke();
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                action(i);
                times[i] = Stopwatch.GetTimestamp() - start;
                bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
                afterEach?.Invoke();
            }
            Array.Sort(times);
            double At(double percentile) => times[(int)Math.Ceiling(Samples * percentile) - 1] * nsPerTick;
            Console.WriteLine(FormattableString.Invariant(
                $"{name},{run},{Samples},{times.Average() * nsPerTick:F1},{At(.50):F1},{At(.95):F1},{At(.99):F1},{(double)bytes / Samples:F1},{api.ApiCalls - calls},{(events?.Sum(e => e.VictimReads) ?? 0) - victims},{api.CatalogReads - catalogs},{Server.Commands - commands}"));
        }
    }
}
