using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using VIP_Armor;
using static VipCoreApi.IVipCoreApi;

var cases = new (string Name, Action Run)[]
{
    ("Unload removes the spawn callback", Unload),
    ("Three hot reloads and pending dispatch", HotReload),
    ("Duplicate initialization and empty lifecycle events", InitializeOnce),
    ("A second module instance must leave the registered owner alone", DuplicateModule),
    ("Partial registration and absent provider", InitializationFailure),
    ("No access, global disable, and disabled states", NoGrant),
    ("Nonpositive armor and missing pawn", NoPawn),
    ("Exact armor and optional item services", Grant),
    ("Configuration and toggle changes take effect at next spawn", LiveSettings),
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

static void Unload()
{
    var api = new TestApi();
    var plugin = Load(api);
    var player = NewPlayer();
    plugin.Unload(false);
    api.PlayerSpawn(player);
    Check(api.SpawnEntries == 0, $"Expected no old handler entries, got {api.SpawnEntries}");
    plugin.Unload(false);
    Check(api.Registered == null && api.Removals == 1, "Unload must unregister once");
}

static void HotReload()
{
    var api = new TestApi();
    var otherCalls = 0;
    api.OnPlayerSpawn += _ => otherCalls++;
    var player = NewPlayer();
    var pawn = player.PlayerPawn.Pawn!;
    var plugin = Load(api);
    var unloadedEntries = new int[3];
    var reloadedEntries = new int[3];
    for (var cycle = 0; cycle < reloadedEntries.Length; cycle++)
    {
        Action pendingSpawn = () => api.PlayerSpawn(player);
        plugin.Unload(true);
        var before = api.SpawnEntries;
        pendingSpawn();
        unloadedEntries[cycle] = api.SpawnEntries - before;

        plugin = Load(api, hotReload: true);
        before = api.SpawnEntries;
        pendingSpawn();
        reloadedEntries[cycle] = api.SpawnEntries - before;
    }

    Check(unloadedEntries.SequenceEqual([0, 0, 0]) && reloadedEntries.SequenceEqual([1, 1, 1]),
        $"Handler entries while unloaded [{string.Join(", ", unloadedEntries)}], after reload [{string.Join(", ", reloadedEntries)}]");
    Check(pawn.ArmorWrites == 3, "The three reloads should yield three armor writes");
    Check(otherCalls == 6, "The unrelated subscriber must receive all six dispatches");
    plugin.Unload(true);
}

static void InitializeOnce()
{
    var api = new TestApi();
    var plugin = Load(api);
    plugin.OnAllPluginsLoaded(false);
    Check(api.Registrations == 1 && api.SpawnSubscribers == 1, "Duplicate initialization registered again");
    Check(api.LoadedSubscribers == 0 && api.RemovedSubscribers == 0, "Empty handlers stayed subscribed");
    plugin.Unload(false);
}

static void InitializationFailure()
{
    var providers = PluginCapability<IVipCoreApi>.Providers;
    providers.Clear();
    var plugin = new VipArmor();
    plugin.Unload(false);
    plugin.OnAllPluginsLoaded(false);
    plugin.Unload(false);

    var api = new TestApi { FailRegistration = true };
    providers["vipcore:core"] = () => api;
    try
    {
        plugin.OnAllPluginsLoaded(false);
        throw new Exception("Registration failure was swallowed");
    }
    catch (InvalidOperationException ex) when (ex.Message == "Registration failed.")
    {
        Check(api.SpawnSubscribers == 0 && api.LoadedSubscribers == 0 && api.RemovedSubscribers == 0,
            "Failed registration retained a subscription");
        Check(api.Registered == null && api.Removals == 1, "Partial registration was retained");
    }

    api.FailRegistration = false;
    plugin.OnAllPluginsLoaded(false);
    Check(api.Registered != null && api.SpawnSubscribers == 1, "Initialization could not be retried");
    plugin.Unload(false);
}

static void DuplicateModule()
{
    var api = new TestApi();
    var owner = Load(api);
    var duplicate = Load(api);
    var player = NewPlayer();
    api.PlayerSpawn(player);
    Check(api.Registrations == 1 && player.PlayerPawn.Pawn!.ArmorWrites == 1,
        "A second module instance registered or granted armor twice");
    duplicate.Unload(false);
    Check(api.Registered != null && api.SpawnSubscribers == 1, "The duplicate removed the active Armor");
    owner.Unload(false);
    Check(api.Registered == null && api.SpawnSubscribers == 0, "The owner left a subscription behind");
}

static void NoGrant()
{
    foreach (var api in new[]
    {
        new TestApi { HasAccess = false },
        new TestApi { CoreEnabled = false },
        new TestApi { ActiveVip = false },
        new TestApi { GloballyDisabled = true },
        new TestApi { State = FeatureState.Disabled },
        new TestApi { State = FeatureState.NoAccess },
    })
    {
        var player = NewPlayer();
        var pawn = player.PlayerPawn.Pawn!;
        Load(api);
        api.PlayerSpawn(player);
        var expectedStateReads = api.CoreEnabled && api.ActiveVip && api.HasAccess && !api.GloballyDisabled ? 1 : 0;
        Check(api.StateReads == expectedStateReads && api.ValueReads == 0, "Rejected spawn did extra VIP lookups");
        Check(player.PlayerPawn.Reads == 0 && pawn.ItemServiceReads == 0, "Rejected spawn touched entity properties");
        Check(pawn.ArmorValue == 125 && pawn.ArmorWrites == 0 && !pawn.Services!.Helmet,
            "Rejected spawn changed equipment");
    }
}

static void NoPawn()
{
    var api = new TestApi();
    Load(api);
    foreach (var value in new[] { 0, -1 })
    {
        var player = NewPlayer();
        var pawn = player.PlayerPawn.Pawn!;
        api.Value = value;
        api.PlayerSpawn(player);
        Check(player.PlayerPawn.Reads == 0, $"Armor {value} resolved the pawn {player.PlayerPawn.Reads} time(s)");
        Check(pawn.ItemServiceReads == 0 && pawn.ArmorWrites == 0 && !pawn.Services!.Helmet,
            "Nonpositive armor changed equipment");
    }

    var missing = new CCSPlayerController();
    api.Value = 100;
    api.PlayerSpawn(missing);
    Check(missing.PlayerPawn.Reads == 1 && api.ValueReads == 3, "Missing pawn must be resolved once and skipped");
}

static void Grant()
{
    var api = new TestApi();
    Load(api);
    foreach (var value in new[] { 1, 100, 150 })
    {
        foreach (var hasServices in new[] { true, false })
        {
            var player = NewPlayer();
            var pawn = player.PlayerPawn.Pawn!;
            if (!hasServices) pawn.Services = null;
            api.Value = value;
            api.PlayerSpawn(player);
            Check(player.PlayerPawn.Reads == 1, "Expected one pawn resolution");
            Check(pawn.ItemServiceReads == 1, $"Expected one ItemServices read, got {pawn.ItemServiceReads}");
            Check(pawn.ArmorWrites == 1 && pawn.ArmorValue == value, $"Expected exactly {value} armor");
            Check(!hasServices || pawn.Services!.Helmet, "A pawn with item services must get a helmet");
        }
    }

    Check(api.ValueReads == 6, "Expected one value read for each of the six grants");
}

static void LiveSettings()
{
    var api = new TestApi();
    var player = NewPlayer();
    var pawn = player.PlayerPawn.Pawn!;
    Load(api);
    api.PlayerSpawn(player);
    Check(pawn.ArmorValue == 100, "Initial group value was ignored");
    api.Value = 50;
    api.PlayerSpawn(player);
    Check(pawn.ArmorValue == 50, "Changed group value was ignored");

    api.State = FeatureState.Disabled;
    api.Value = 150;
    pawn.Services!.Helmet = false;
    api.PlayerSpawn(player);
    Check(pawn.ArmorValue == 50 && pawn.ArmorWrites == 2 && !pawn.Services.Helmet, "Disabled spawn granted equipment");
    api.State = FeatureState.Enabled;
    api.PlayerSpawn(player);
    Check(pawn.ArmorValue == 150 && pawn.ArmorWrites == 3 && pawn.Services.Helmet, "Re-enabled spawn did not grant equipment");
}

static CCSPlayerController NewPlayer()
{
    var player = new CCSPlayerController();
    player.PlayerPawn.Pawn = new CCSPlayerPawn();
    return player;
}

static VipArmor Load(TestApi api, bool hotReload = false)
{
    PluginCapability<IVipCoreApi>.Providers["vipcore:core"] = () => api;
    var plugin = new VipArmor();
    plugin.OnAllPluginsLoaded(hotReload);
    return plugin;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
