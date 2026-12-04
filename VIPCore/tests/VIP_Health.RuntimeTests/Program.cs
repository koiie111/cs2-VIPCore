using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using VIP_Health;
using static VipCoreApi.IVipCoreApi;

var cases = new (string Name, Action Run)[]
{
    ("Unload and three reloads", Reload),
    ("Core disabled while spawn is pending", CoreDisabled),
    ("Idempotent initialization and duplicate copy", Ownership),
    ("Missing provider and partial registration", InitializationFailure),
    ("Access, feature states and removal", Access),
    ("Nonpositive values and invalid pawn", NoPawn),
    ("Exact health, maximum and network update", Grant),
    ("Pending spawn uses current settings", LiveSettings),
};

var failures = 0;
foreach (var (name, run) in cases)
{
    try
    {
        run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
    }
}
return failures == 0 ? 0 : 1;

static void Reload()
{
    var api = new TestApi();
    var otherCalls = 0;
    api.OnPlayerSpawn += _ => otherCalls++;
    var player = NewPlayer(out var pawn);
    var plugin = Load(api);
    for (var cycle = 0; cycle < 3; cycle++)
    {
        Action pending = () => api.PlayerSpawn(player);
        plugin.Unload(true);
        var before = api.SpawnEntries;
        pending();
        Check(api.SpawnEntries == before, "Unloaded module still receives pending spawns.");
        plugin.Unload(true);
        plugin = Load(api, true);
        pending();
        Check(api.SpawnEntries == before + 1, "Reload must leave exactly one Health callback.");
    }
    plugin.Unload(false);
    Check(otherCalls == 6 && pawn.Notifications == 3 && api.SpawnSubscribers == 1,
        "Expected three grants and an intact unrelated subscriber.");
}

static void CoreDisabled()
{
    var api = new TestApi();
    Load(api);
    var player = NewPlayer(out var pawn);
    Action pending = () => api.PlayerSpawn(player);
    api.CoreEnabled = false;
    pending();
    CheckUntouched(player, pawn);
}

static void Ownership()
{
    var api = new TestApi { EmptyGroups = true };
    var owner = Load(api);
    owner.OnAllPluginsLoaded(true);
    var duplicate = Load(api, true);
    duplicate.Unload(true);
    Check(api.Registrations == 1 && api.Registered != null && api.SpawnSubscribers == 1,
        "The original copy must retain sole ownership of Health.");
    Check(api.LoadedSubscribers == 0 && api.RemovedSubscribers == 0, "Unused lifecycle subscribers remain.");
    var player = NewPlayer(out var pawn);
    api.PlayerSpawn(player);
    Check(pawn.Notifications == 1, "The original copy must still grant HP.");
}

static void InitializationFailure()
{
    var providers = PluginCapability<IVipCoreApi>.Providers;
    providers.Clear();
    var plugin = new VipHealth();
    plugin.OnAllPluginsLoaded(false);
    providers["vipcore:core"] = () => null;
    plugin.OnAllPluginsLoaded(true);
    plugin.Unload(false);

    var api = new TestApi { FailRegistration = true };
    providers["vipcore:core"] = () => api;
    try
    {
        plugin.OnAllPluginsLoaded(true);
        throw new Exception("Registration should have failed.");
    }
    catch (InvalidOperationException ex) when (ex.Message == "Registration failed.")
    {
    }

    Check(api.SpawnSubscribers == 0 && api.LoadedSubscribers == 0 && api.RemovedSubscribers == 0 &&
          api.Registered == null && api.Removals == 1, "Partial registration leaked state.");
    plugin.Unload(false);
    api.FailRegistration = false;
    plugin.OnAllPluginsLoaded(true);
    Check(api.Registrations == 2 && api.SpawnSubscribers == 1, "Retry did not register exactly once.");
}

static void Access()
{
    var api = new TestApi();
    Load(api);
    var player = NewPlayer(out var pawn);
    Action pending = () => api.PlayerSpawn(player);
    api.ActiveVip = false;
    pending();
    api.ActiveVip = true;
    api.HasAccess = false;
    pending();
    api.HasAccess = true;
    api.GloballyDisabled = true;
    pending();
    api.GloballyDisabled = false;
    api.State = FeatureState.Disabled;
    pending();
    api.State = FeatureState.NoAccess;
    pending();
    CheckUntouched(player, pawn);
    Check(api.ValueReads == 0, "Rejected grants must not read the value.");
}

static void NoPawn()
{
    var api = new TestApi { Value = 0 };
    Load(api);
    var player = NewPlayer(out var pawn);
    api.PlayerSpawn(player);
    api.Value = -5;
    api.PlayerSpawn(player);
    CheckUntouched(player, pawn);

    api.Value = 105;
    player.PlayerPawn.Pawn = null;
    api.PlayerSpawn(player);
    player.PlayerPawn.Pawn = pawn;
    pawn.IsValid = false;
    api.PlayerSpawn(player);
    Check(player.PlayerPawn.Reads == 2 && pawn.HealthWrites == 0 && pawn.MaxHealthWrites == 0 &&
          pawn.Notifications == 0, "Missing or invalid pawn must not receive writes.");
}

static void Grant()
{
    var api = new TestApi();
    Load(api);
    foreach (var value in new[] { 75, 100, 103, 105 })
    {
        var player = NewPlayer(out var pawn);
        pawn.Health = value;
        pawn.MaxHealth = 101;
        var before = api.ValueReads;
        api.Value = value;
        api.PlayerSpawn(player);
        Check(pawn.Health == value && pawn.MaxHealth == value, $"Expected {value} HP and maximum.");
        Check(pawn.HealthWrites == 2 && pawn.MaxHealthWrites == 2 && pawn.Notifications == 1 &&
              player.PlayerPawn.Reads == 1 && api.ValueReads == before + 1, "Expected exactly one grant.");
    }
}

static void LiveSettings()
{
    var api = new TestApi { Value = 103, State = FeatureState.Disabled };
    Load(api);
    var player = NewPlayer(out var pawn);
    Action pending = () => api.PlayerSpawn(player);
    api.Value = 105;
    api.State = FeatureState.Enabled;
    pending();
    Check(pawn.Health == 105 && pawn.MaxHealth == 105 && pawn.Notifications == 1,
        "Pending spawn must use the current value and toggle.");
}

static VipHealth Load(TestApi api, bool hotReload = false)
{
    PluginCapability<IVipCoreApi>.Providers["vipcore:core"] = () => api;
    var plugin = new VipHealth();
    plugin.OnAllPluginsLoaded(hotReload);
    return plugin;
}

static CCSPlayerController NewPlayer(out CCSPlayerPawn pawn)
{
    var player = new CCSPlayerController();
    pawn = new CCSPlayerPawn();
    player.PlayerPawn.Pawn = pawn;
    return player;
}

static void CheckUntouched(CCSPlayerController player, CCSPlayerPawn pawn) =>
    Check(player.PlayerPawn.Reads == 0 && pawn.HealthWrites == 0 && pawn.MaxHealthWrites == 0 &&
          pawn.Notifications == 0, "Rejected grant accessed or modified the pawn.");

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
