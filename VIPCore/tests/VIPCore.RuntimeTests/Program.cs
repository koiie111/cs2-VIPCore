using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging.Abstractions;
using VIPCore;
using VipCoreApi;
using CoreApi = VIPCore.VipCoreApi;

const ulong Player = 1;
var core = (VipCore)RuntimeHelpers.GetUninitializedObject(typeof(VipCore));
typeof(VipCore).GetField(nameof(VipCore.Users))!.SetValue(core, new ConcurrentDictionary<ulong, User>());
typeof(VipCore).GetField(nameof(VipCore.Features))!.SetValue(core, new ConcurrentDictionary<string, Feature>());
core.CoreConfig = new VIPCore.CoreConfig { VipLogging = false };
core.Logger = NullLogger.Instance;
core.Config = JsonSerializer.Deserialize<Config>("""
    {"Groups":{"VIP":{"Values":{"Count":0,"Ratio":-1.25,"Enabled":false,"Name":"abc","Empty":"","Null":null,
    "Invalid":"123","BadString":"\uD800","List":[1,2],"Map":{"x":1},"Model":{"Value":3}}},
    "Other":{"Values":{"Count":2}}}}
    """)!;
var api = new CoreApi(core, Path.GetTempPath());
core.VipApi = api;
core.Users[Player] = new User { name = "test", group = "VIP" };
core.Config.Groups["VIP"].Values["Null"] = JsonDocument.Parse("null").RootElement.Clone();

if (args.Contains("--benchmark"))
{
    Bench("int, logging off", () => api.GetFeatureValue<int>(Player, "Count"));
    Bench("float, logging off", () => api.GetFeatureValue<float>(Player, "Ratio"));
    Bench("bool, logging off", () => api.GetFeatureValue<bool>(Player, "Enabled"));
    Bench("string, logging off", () => api.GetFeatureValue<string>(Player, "Name"));
    Bench("json, logging off", () => api.GetFeatureValue<JsonElement>(Player, "Map"));
    Bench("list, logging off", () => api.GetFeatureValue<List<int>>(Player, "List"));
    core.CoreConfig = new VIPCore.CoreConfig { VipLogging = true };
    Bench("int, logger filters", () => api.GetFeatureValue<int>(Player, "Count"));
    CookieTests(core, benchmark: true);
    return;
}

Require(api.GetFeatureValue<int>(Player, "Count") == 0, "Zero");
Require(api.GetFeatureValue<float>(Player, "Ratio") == -1.25f, "Negative fractional value");
Require(!api.GetFeatureValue<bool>(Player, "Enabled"), "False");
Require(api.GetFeatureValue<string>(Player, "Empty") == "", "Empty string");
Require(api.GetFeatureValue<string?>(Player, "Null") is null, "Null string");
Require(api.GetFeatureValue<JsonElement>(Player, "Null").ValueKind == JsonValueKind.Null, "JSON null");
Require(api.GetFeatureValue<int?>(Player, "Null") is null, "Nullable number");
Require(api.GetFeatureValue<float>(Player, "Count") == 0, "Second type");
Require(api.GetFeatureValue<Model>(Player, "Model").Value == 3, "Custom type");
Require(api.GetFeatureValue<int[]>(Player, "List").SequenceEqual([1, 2]), "Array");
api.GetFeatureValue<List<int>>(Player, "List").Clear();
Require(api.GetFeatureValue<List<int>>(Player, "List").SequenceEqual([1, 2]), "List independence");
api.GetFeatureValue<Dictionary<string, int>>(Player, "Map").Clear();
Require(api.GetFeatureValue<Dictionary<string, int>>(Player, "Map")["x"] == 1, "Dictionary independence");
Expect<JsonException>(() => api.GetFeatureValue<int>(Player, "Invalid"), "String cannot be parsed as a number");
Expect<JsonException>(() => api.GetFeatureValue<bool>(Player, "Null"), "Null cannot be parsed as a bool");
Expect<InvalidOperationException>(() => api.GetFeatureValue<string>(Player, "BadString"), "Invalid escaped string");
Require(api.GetFeatureValue<string>(Player, "Name") == "abc", "Original string");
core.Config.Groups["VIP"].Values["Name"] = JsonSerializer.SerializeToElement("replacement");
Require(api.GetFeatureValue<string>(Player, "Name") == "replacement", "String cache follows value replacement");
Expect<KeyNotFoundException>(() => api.GetFeatureValue<int>(Player, "Missing"), "Missing feature");
Expect<InvalidOperationException>(() => api.GetFeatureValue<int>(2, "Count"), "Missing user");
core.Users[Player].group = "Other";
Require(api.GetFeatureValue<int>(Player, "Count") == 2, "Group change");
core.Config.Groups["Other"].Values["Count"] = JsonSerializer.SerializeToElement(4);
Require(api.GetFeatureValue<int>(Player, "Count") == 4, "Value replacement");

var calls = 0;
api.OnPlayerSpawn += _ => calls++;
for (var index = 0; index < 100; index++)
{
    var feature = new TestFeature(api);
    api.RegisterFeature(feature);
    api.UnRegisterFeature(feature);
    api.PlayerSpawn(null!);
    api.OnPlayerLoaded(null!, "VIP");
    api.OnPlayerRemoved(null!, "VIP");
    Require(feature.Calls == 0, "Unregistered module receives no events");
}
Require(calls == 100, "Independent subscriber preserved");
var previous = new TestFeature(api);
api.PlayerRemoved -= previous.OnPlayerRemoved;
api.RegisterFeature(previous);
api.UnRegisterFeature(previous);
api.RegisterFeature(previous);
api.PlayerSpawn(null!);
api.OnPlayerLoaded(null!, "VIP");
api.OnPlayerRemoved(null!, "VIP");
Require(previous.Calls == 2, "Re-registration restores only former subscriptions");
api.UnRegisterFeature(previous);
var replacement = new TestFeature(api);
api.RegisterFeature(replacement);
api.UnRegisterFeature(previous);
api.PlayerSpawn(null!);
Require(previous.Calls == 2 && replacement.Calls == 1, "Stale removal preserves replacement");

CookieTests(core, benchmark: false);
var sessions = new uint[70];
typeof(VipCore).GetField("_clientSessionGenerations", BindingFlags.Instance | BindingFlags.NonPublic)!
    .SetValue(core, sessions);
typeof(VipCore).GetField("_vipOperationVersions", BindingFlags.Instance | BindingFlags.NonPublic)!
    .SetValue(core, new uint[70]);
var earlier = core.BeginVipOperation(1, Player);
var later = core.BeginVipOperation(1, Player);
Require(!core.IsCurrentOperation(earlier) && core.IsCurrentOperation(later), "Late response cannot replace newer query");
core.InvalidateVipOperation(1);
Require(!core.IsCurrentOperation(later), "Manual change supersedes pending read");
var disconnected = core.BeginVipOperation(1, Player);
sessions[1]++;
Require(!core.IsCurrentOperation(disconnected, requireLatest: false), "Slot reuse invalidates old session");
var login = core.BeginVipOperation(1, Player);
var paid = core.Users[Player];
core.Users.Clear();
var nightVip = new User { name = "test", group = "Night" };
Require(core.TryRegisterGrant(1, Player, nightVip, isTemporary: true), "Temporary grant during login");
Require(core.ShouldApplyVipLoad(login, paid), "A stored VIP supersedes a concurrent session grant");
Require(!core.ShouldApplyVipLoad(login, null), "An empty login result preserves the session grant");
core.Users.Clear();
Require(core.TryRegisterGrant(1, Player, paid, isTemporary: false), "Persistent grant during login");
Require(!core.ShouldApplyVipLoad(login, null) && !core.ShouldApplyVipLoad(login, paid),
    "A persistent grant supersedes the pending login");
if (int.TryParse(Environment.GetEnvironmentVariable("VIPCORE_TEST_DB_PORT"), out var databasePort))
    await DatabaseTests.Run(core, databasePort);
Console.WriteLine("VIPCore runtime tests passed.");

static void CookieTests(VipCore core, bool benchmark)
{
    var dir = Directory.CreateTempSubdirectory("vipcore-runtime-tests-");
    try
    {
        foreach (var size in benchmark ? new[] { 0, 100, 1_000, 10_000 } : new[] { 3 })
        {
            var cookies = new CoreApi(core, dir.FullName);
            for (ulong id = 1; id <= (ulong)size; id++)
            {
                cookies.SetPlayerCookie(id, "selection", "default");
                cookies.SetPlayerCookie(id, "mode", 1);
            }

            var samples = new double[9];
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < samples.Length; i++)
            {
                var start = Stopwatch.GetTimestamp();
                cookies.SaveCookies();
                samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Array.Sort(samples);
            if (benchmark)
                Console.WriteLine(FormattableString.Invariant(
                    $"cookie save {size,5} {samples[4]:F3} ms [{samples[0]:F3}..{samples[^1]:F3}] {bytes / samples.Length} B"));
            else
            {
                var reloaded = new CoreApi(core, dir.FullName);
                reloaded.LoadCookies();
                Require(reloaded.GetPlayerCookie<int>(1, "mode") == 1, "Persisted mode");
                Require(reloaded.GetPlayerCookie<string>(3, "selection") == "default", "Persisted selection");
                Require(reloaded.GetPlayerCookie<float>(1, "mode") == 1f, "Read cookie with a second type");
                Require(!Directory.EnumerateFiles(dir.FullName, "*.tmp").Any(), "No temporary files left");
            }
        }
    }
    finally
    {
        dir.Delete(recursive: true);
    }
}

static void Bench<T>(string name, Func<T> get)
{
    const int operations = 200_000;
    T result = default!;
    for (var i = 0; i < operations; i++) result = get();
    var samples = new double[9];
    long bytes = 0;
    for (var sample = 0; sample < samples.Length; sample++)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < operations; i++) result = get();
        samples[sample] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / operations;
        bytes += GC.GetAllocatedBytesForCurrentThread() - before;
    }
    Array.Sort(samples);
    GC.KeepAlive(result);
    Console.WriteLine(FormattableString.Invariant(
        $"{name,-20} {samples[4],8:F1} ns/op [{samples[0]:F1}..{samples[^1]:F1}] {bytes / (double)(operations * samples.Length),7:F1} B/op"));
}

static void Require(bool expected, string scenario)
{
    if (!expected) throw new InvalidOperationException(scenario);
}

static void Expect<T>(Action action, string scenario) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException(scenario);
}

sealed class Model
{
    public int Value { get; set; }
}

sealed class TestFeature(IVipCoreApi api) : VipFeatureBase(api)
{
    public override string Feature => "test";
    public int Calls { get; private set; }
    public override void OnPlayerSpawn(CCSPlayerController player) => Calls++;
    public override void OnPlayerLoaded(CCSPlayerController player, string group) => Calls++;
    public override void OnPlayerRemoved(CCSPlayerController player, string group) => Calls++;
}
