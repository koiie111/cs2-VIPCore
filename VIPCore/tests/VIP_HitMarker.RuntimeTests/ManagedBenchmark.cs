using System.Diagnostics;
using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

internal static partial class Program
{
    private static int RunManagedBenchmark()
    {
        Console.WriteLine($"Managed stub comparison ({(_baseline ? "baseline" : "candidate")}): allocations include fixture work; timings are not native or LAN measurements.");
        Console.WriteLine("scenario,n,feature_reads,cookie_reads,roster_walks,creates,timers,hot_add,hot_remove,hot_calls,allocated_B_per_dispatch,p50_us,p95_us,p99_us");
        SampleHits("default-off", cookie: null, spectators: false);
        SampleHits("explicit-off", """{"m":"off"}""", spectators: false);
        SampleHits("on-no-observers", """{"m":"first","sp":false}""", spectators: false);
        SampleHits("on-8-observers", """{"m":"first"}""", spectators: true);
        SampleIdle();
        return 0;
    }

    private static void SampleHits(string name, string? cookie, bool spectators)
    {
        const int n = 4000;
        var f = new Fixture(cookie);
        var ev = new EventPlayerHurt(f.Shooter, f.Victim);
        for (var i = 0; i < 24; i++)
        {
            var viewer = f.Player(i + 10, alive: !spectators || i >= 8);
            if (spectators && i < 8) Observe(viewer, f.Shooter);
        }
        for (var i = 0; i < 512; i++) f.Plugin.Fire(ev);
        var valueBefore = f.Core.ValueReads;
        var cookieBefore = f.Core.CookieReads;
        var walksBefore = Utilities.PlayerWalks;
        var createBefore = Utilities.CreateAttempts;
        var timersBefore = f.Plugin.Timers.Count;
        var addBefore = f.Plugin.HotRegistrations;
        var removeBefore = f.Plugin.HotRemovals;
        var samples = new long[n];
        var bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < n; i++)
        {
            var start = Stopwatch.GetTimestamp();
            f.Plugin.Fire(ev);
            samples[i] = Stopwatch.GetTimestamp() - start;
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
        PrintSample(name, samples, bytes, f.Core.ValueReads - valueBefore, f.Core.CookieReads - cookieBefore,
            Utilities.PlayerWalks - walksBefore, Utilities.CreateAttempts - createBefore, f.Plugin.Timers.Count - timersBefore,
            f.Plugin.HotRegistrations - addBefore, f.Plugin.HotRemovals - removeBefore, 0);
    }

    private static void SampleIdle()
    {
        const int n = 4000;
        var f = new Fixture();
        f.Hit();
        f.Step(1);
        f.Step(2);
        DrainWorld();
        var view = new CCheckTransmitInfoList((new CCheckTransmitInfo(), f.Shooter));
        var calls = 0;
        Action<Listeners.OnTick> tick = callback => { calls++; callback(); };
        Action<Listeners.CheckTransmit> transmit = callback => { calls++; callback(view); };
        var samples = new long[n];
        var bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < n; i++)
        {
            var start = Stopwatch.GetTimestamp();
            f.Plugin.Invoke(tick);
            f.Plugin.Invoke(transmit);
            samples[i] = Stopwatch.GetTimestamp() - start;
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
        // Idle counters describe registration/teardown over the whole transition into the sampled idle state.
        PrintSample("idle-tick+transmit", samples, bytes, 0, 0, 0, 0, 0, f.Plugin.HotRegistrations, f.Plugin.HotRemovals, calls);
    }

    private static void PrintSample(string name, long[] samples, long bytes, int reads, int cookies, int walks, int creates,
        int timers, int additions, int removals, int calls)
    {
        Array.Sort(samples);
        double Percentile(double q) => samples[(int)Math.Ceiling(samples.Length * q) - 1] * 1_000_000.0 / Stopwatch.Frequency;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name},{samples.Length},{reads},{cookies},{walks},{creates},{timers},{additions},{removals},{calls},{(double)bytes / samples.Length:F2},{Percentile(.50):F3},{Percentile(.95):F3},{Percentile(.99):F3}"));
    }
}
