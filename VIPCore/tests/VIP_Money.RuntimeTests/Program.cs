using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Cvars;
using VIP_Money;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

var checks = 0;
void Check(bool condition, string scenario)
{
    checks++;
    if (!condition) throw new InvalidOperationException(scenario);
}

var plugin = new VipMoney();
plugin.Load(false);
plugin.OnAllPluginsLoaded(false);
plugin.Unload(false);

var api = new TestApi();
PluginCapability<IVipCoreApi>.Provider = api;
api.Occupied = true;
plugin.OnAllPluginsLoaded(false);
plugin.Unload(false);
Check(api.Subscribers == 0 && api.Unregistrations == 0, "another module owns the key");
api.Occupied = false;
api.FailRegistration = true;
try
{
    plugin.OnAllPluginsLoaded(false);
    throw new Exception("registration should fail");
}
catch (TestRegistrationException) { }
Check(api.Subscribers == 0 && api.Feature is null, "partial registration rolled back");
api.FailRegistration = false;
plugin.OnAllPluginsLoaded(false);
plugin.OnAllPluginsLoaded(false);
Check(api.Subscribers == 1, "only the active spawn callback is attached");

var player = new CCSPlayerController();
var services = player.Services!;
var laterCallbacks = 0;
void Later(CCSPlayerController _) => laterCallbacks++;
api.OnPlayerSpawn += Later;
void Spawn(int start, int expected, string scenario)
{
    services.Balance = start;
    var before = Utilities.Notifications;
    var laterBefore = laterCallbacks;
    api.Spawn(player);
    Check(services.Balance == expected, scenario + " balance");
    Check(Utilities.Notifications - before == (start == expected ? 0 : 1), scenario + " replication");
    Check(laterCallbacks == laterBefore + 1, scenario + " subsequent callback");
}

var halftime = new TestConVar<bool>(true);
var maxRounds = new TestConVar<int>(25);
var maxMoney = new TestConVar<int>(16000);
ConVar.Variables["mp_halftime"] = halftime;
ConVar.Variables["mp_maxrounds"] = maxRounds;
ConVar.Variables["mp_maxmoney"] = maxMoney;
Utilities.Proxy = new();
foreach (var (hasFeature, state) in new[]
{
    (false, FeatureState.Enabled), (true, FeatureState.Disabled), (true, FeatureState.NoAccess)
})
{
    api.HasFeature = hasFeature;
    api.State = state;
    Spawn(800, 800, "access denied");
}
Check(Utilities.Searches == 0 && ConVar.Searches.Count == 0 && player.ServiceReads == 0 && api.ValueReads == 0,
    "access denial avoids engine work");
api.HasFeature = true;
api.State = FeatureState.Enabled;

foreach (var (value, start) in new (string, int)[]
{
    ("6000", 800), ("++6000", 800), ("++6000", 15000), ("6000", 6000), ("++0", 800),
    ("  -50 ", 800), ("++ -50 ", 800), ("prefix++ +20 ++ignored", 800), ("22000", 800),
    ("0", 800), ("++6000", 16000), ("++1", int.MaxValue)
})
{
    api.Value = value;
    var expected = value.Contains("++", StringComparison.Ordinal)
        ? unchecked(start + int.Parse(value.Split("++")[1]))
        : int.Parse(value);
    var accountLookups = services.AccountLookups;
    Spawn(start, Math.Min(16000, expected), value);
    Check(services.AccountLookups == accountLookups + 1, "one Account lookup");
}
Check(Utilities.Searches == 1 && ConVar.Searches.Count == 3, "cached rules proxy and cvars");

api.Value = "++6000";
Spawn(800, 6800, "first spawn");
Spawn(6800, 12800, "same player respawns");
maxMoney.Value = 9000;
Spawn(6800, 9000, "changed ceiling");
api.Value = "1500";
Spawn(9000, 1500, "group value changed");
foreach (var value in new[] { null, "", " ", "++", "a++bad++7", "2147483648", "++2147483648" })
{
    api.Value = value;
    Spawn(800, 800, "invalid config");
}
api.WrongJsonType = true;
Spawn(800, 800, "wrong JSON type");
api.WrongJsonType = false;
api.Value = "6000";
player.Services = null;
Spawn(800, 800, "no money services");
player.Services = services;

var rules = Utilities.Proxy.GameRules!;
foreach (var (rounds, restart, half, limit) in new[]
{
    (0, false, false, 25), (12, false, true, 25), (12, false, true, 24),
    (12, false, true, 26), (12, false, false, 25), (5, true, true, 25), (5, false, true, 25)
})
{
    rules.TotalRoundsPlayed = rounds;
    rules.GameRestart = restart;
    halftime.Value = half;
    maxRounds.Value = limit;
    var pistol = rounds == 0 || (half && rounds == limit / 2) || restart;
    Spawn(800, pistol ? 800 : 6000, $"round {rounds}, restart {restart}, halftime {half}, max {limit}");
}

Utilities.Proxy.IsValid = false;
Utilities.Proxy = null;
Spawn(800, 800, "no proxy");
Utilities.Proxy = new() { GameRules = null };
Spawn(800, 6000, "live proxy with no rules");
Utilities.Proxy = new() { GameRules = new() { TotalRoundsPlayed = 0 } };
plugin.EndMap();
Spawn(800, 800, "map ends while old proxy was valid");
Utilities.Proxy.GameRules = new();
halftime.Value = false;
ConVar.Variables.Remove("mp_maxmoney");
ConVar.Searches.Clear();
Spawn(800, 800, "maxmoney missing");
Check(!ConVar.Searches.Contains("mp_maxrounds"), "disabled halftime avoids maxrounds lookup");
ConVar.Variables["mp_maxmoney"] = maxMoney;
Spawn(800, 6000, "missing cvar retried");

api.OnPlayerSpawn -= Later;
plugin.Unload(true);
plugin.Unload(true);
Check(api.Subscribers == 0 && api.Feature is null, "idempotent unload");
plugin = new VipMoney();
plugin.Load(true);
plugin.OnAllPluginsLoaded(true);
api.OnPlayerSpawn += Later;
api.Value = "++6000";
Spawn(800, 6800, "single award after reload");
api.OnPlayerSpawn -= Later;
plugin.Unload(true);
Console.WriteLine($"Passed {checks} VIP_Money checks.");

sealed class TestRegistrationException : Exception;

sealed class TestApi : IVipCoreApi
{
    public event Action<CCSPlayerController>? OnPlayerSpawn;
    public event Action<CCSPlayerController, string>? PlayerLoaded;
    public event Action<CCSPlayerController, string>? PlayerRemoved;
    public VipFeatureBase? Feature { get; private set; }
    public bool Occupied { get; set; }
    public bool FailRegistration { get; set; }
    public bool HasFeature { get; set; } = true;
    public bool WrongJsonType { get; set; }
    public string? Value { get; set; } = "6000";
    public FeatureState State { get; set; } = FeatureState.Enabled;
    public int Unregistrations { get; private set; }
    public int ValueReads { get; private set; }
    public int Subscribers => (OnPlayerSpawn?.GetInvocationList().Length ?? 0)
        + (PlayerLoaded?.GetInvocationList().Length ?? 0) + (PlayerRemoved?.GetInvocationList().Length ?? 0);

    public void Spawn(CCSPlayerController player) => OnPlayerSpawn?.Invoke(player);

    public void RegisterFeature(VipFeatureBase feature)
    {
        Feature = feature;
        if (FailRegistration) throw new TestRegistrationException();
    }

    public void UnRegisterFeature(VipFeatureBase feature)
    {
        Unregistrations++;
        if (ReferenceEquals(Feature, feature)) Feature = null;
    }

    public IEnumerable<(string feature, object value)> GetAllRegisteredFeatures()
    {
        if (Occupied || Feature is not null) yield return ("Money", "");
    }

    public bool PlayerHasFeature(CCSPlayerController player, string feature) => HasFeature;
    public FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature) => State;

    public T GetFeatureValue<T>(CCSPlayerController player, string feature)
    {
        ValueReads++;
        if (WrongJsonType) throw new JsonException();
        return (T)(object?)Value!;
    }
}
