using System.Diagnostics;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using static Program;
using static VipCoreApi.IVipCoreApi;

internal static class ManagedBenchmark
{
    internal static int Run(string[] args)
    {
        var iterations = int.Parse(Option(args, "--iterations") ?? "50000");
        if (iterations < 1000) throw new ArgumentOutOfRangeException(nameof(iterations), "Use >=1000 samples");
        const int warmup = 10000;
        var warmupMilliseconds = int.Parse(Option(args, "--warmup-ms") ?? "1000");
        if (warmupMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(warmupMilliseconds));
        var rows = new List<object>();
        foreach (var apiMode in new[] { "notifying", "legacy" })
        foreach (var scenario in new[] { "non-vip", "disabled", "team", "off", "normal-private", "normal-spectators", "headshot", "emit" })
        {
            using var f = new Fixture(notifying: apiMode == "notifying", json: scenario == "emit" ? "[{\"name\":\"Emit\",\"emit\":\"UI.Ping\"}]" : null);
            f.Cookie("hitsound_spectators", scenario is "normal-spectators" or "emit" ? 1 : 2);
            // Fixed 20-controller roster including four dead spectators of the attacker.
            for (var slot = 3; slot <= 20; slot++)
                if (slot <= 6) f.Spectator(slot); else Fixture.Player(slot);
            if (scenario == "non-vip") f.Api.Groups.Remove(f.Attacker.SteamID);
            if (scenario == "disabled") f.Api.States[f.Attacker.SteamID] = FeatureState.Disabled;
            if (scenario == "team") f.Victim.Team = f.Attacker.Team;
            if (scenario == "off") f.Cookie("hitsound_normal", "off");
            if (scenario == "headshot") f.Cookie("hitsound_hs", "Head");
            var ev = new EventPlayerHurt { Attacker = f.Attacker, Userid = f.Victim, Hitgroup = scenario == "headshot" ? 1 : 0 };
            // Invocation is through the registered public CSS callback, not private-name reflection.
            var callback = (Func<EventPlayerHurt, GameEventInfo, HookResult>)f.Plugin.Events[typeof(EventPlayerHurt)];
            var info = new GameEventInfo();
            CCSPlayerController.RecordOutput = false;
            var warmupStarted = Stopwatch.GetTimestamp();
            long warmupIterations = 0;
            do
            {
                for (var i = 0; i < 1000; i++) callback(ev, info);
                warmupIterations += 1000;
            } while (warmupIterations < warmup || Stopwatch.GetElapsedTime(warmupStarted).TotalMilliseconds < warmupMilliseconds);
            var warmupElapsedMs = Stopwatch.GetElapsedTime(warmupStarted).TotalMilliseconds;
            var deserialize = f.Api.Deserializations; var cookies = f.Api.CookieReads;
            var vip = f.Api.VipChecks; var access = f.Api.AccessChecks; var state = f.Api.StateChecks; var groups = f.Api.GroupReads;
            var scans = Utilities.PlayerScans; var lookups = Utilities.SlotLookups;
            var commands = CCSPlayerController.CommandCount; var sounds = CCSPlayerController.SoundCount; var recipients = CCSPlayerController.RecipientCount;
            var gen0 = GC.CollectionCount(0); var gen1 = GC.CollectionCount(1); var gen2 = GC.CollectionCount(2);
            var times = new long[iterations];
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < iterations; i++)
            {
                var before = Stopwatch.GetTimestamp(); callback(ev, info); times[i] = Stopwatch.GetTimestamp() - before;
            }
            var elapsed = Stopwatch.GetTimestamp() - start;
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            var emitted = CCSPlayerController.SoundCount - sounds; var commanded = CCSPlayerController.CommandCount - commands;
            var expectedRecipients = scenario is "non-vip" or "disabled" or "team" or "off" ? 0 : scenario is "normal-spectators" or "emit" ? 5 : 1;
            Equal((long)iterations * expectedRecipients, CCSPlayerController.RecipientCount - recipients, $"{apiMode}/{scenario} recipients");
            Equal(scenario == "emit" ? (long)iterations : 0, emitted, "emit count");
            Array.Sort(times);
            double Ns(long ticks) => ticks * (1_000_000_000d / Stopwatch.Frequency);
            rows.Add(new
            {
                Api = apiMode, Scenario = scenario, Iterations = iterations,
                WarmupIterations = warmupIterations, WarmupElapsedMs = warmupElapsedMs,
                NsPerOp = Ns(elapsed) / iterations, BytesPerOp = (double)allocated / iterations,
                P50Ns = Ns(times[(int)((iterations - 1) * .50)]), P95Ns = Ns(times[(int)((iterations - 1) * .95)]), P99Ns = Ns(times[(int)((iterations - 1) * .99)]),
                Deserializations = f.Api.Deserializations - deserialize, CookieReads = f.Api.CookieReads - cookies,
                VipChecks = f.Api.VipChecks - vip, AccessChecks = f.Api.AccessChecks - access, StateChecks = f.Api.StateChecks - state,
                GroupReads = f.Api.GroupReads - groups, PlayerScans = Utilities.PlayerScans - scans, SlotLookups = Utilities.SlotLookups - lookups,
                Commands = commanded, Emits = emitted, Recipients = CCSPlayerController.RecipientCount - recipients,
                Gen0 = GC.CollectionCount(0) - gen0, Gen1 = GC.CollectionCount(1) - gen1, Gen2 = GC.CollectionCount(2) - gen2
            });
        }
        var report = JsonSerializer.Serialize(new
        {
            Label = Option(args, "--label") ?? "unspecified", Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            OS = System.Runtime.InteropServices.RuntimeInformation.OSDescription, Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            Environment.ProcessorCount, ServerGC = System.Runtime.GCSettings.IsServerGC,
            TieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "runtime-default",
            TieredPGO = Environment.GetEnvironmentVariable("DOTNET_TieredPGO") ?? "runtime-default",
            WarmupMinimumIterations = warmup, WarmupMinimumMilliseconds = warmupMilliseconds, Stopwatch.Frequency,
            Notes = "Managed single-thread callback model only; recording disabled, no forced GC, 20 controllers/four observers. Includes timestamp sampling overhead. Not native engine/recipient/network latency.",
            Results = rows
        }, new JsonSerializerOptions { WriteIndented = true });
        if (Option(args, "--output") is { } path) File.WriteAllText(path, report);
        Console.WriteLine(report);
        return 0;
    }
    private static string? Option(string[] args, string key)
    {
        var index = Array.IndexOf(args, key); return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
