using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using VIP_Healthshot;
using static VipCoreApi.IVipCoreApi;

var cases = new (string Name, Action Run)[]
{
    ("Unload removes the spawn callback", Unload),
    ("Three hot reloads and pending dispatch", HotReload),
    ("Duplicate initialization and empty lifecycle events", InitializeOnce),
    ("A second module instance must leave the registered owner alone", DuplicateModule),
    ("Partial registration and absent provider", InitializationFailure),
    ("A late provider registers once and unload cancels pending discovery", LateProvider),
    ("No access, global disable, and disabled states", NoGrant),
    ("Nonpositive target and missing entity services", NoPawn),
    ("Top up the deficit with one pawn lookup saved", Grant),
    ("Second give uses the current pawn", PawnChangesDuringGive),
    ("Death or disconnect cancels outstanding grants", InterruptedGrant),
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
    Check(pawn.Services!.Gives == 2, "Repeated spawns must stop giving when the target is full");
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
    var plugin = new VipHealthshot();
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
    Check(api.Registrations == 1 && player.PlayerPawn.Pawn!.Services!.Gives == 2,
        "A second module instance registered twice or gave the wrong number of items");
    duplicate.Unload(false);
    Check(api.Registered != null && api.SpawnSubscribers == 1, "The duplicate removed the active Healthshot");
    owner.Unload(false);
    Check(api.Registered == null && api.SpawnSubscribers == 0, "The owner left a subscription behind");
}

static void LateProvider()
{
    var providers = PluginCapability<IVipCoreApi>.Providers;
    providers.Clear();
    var plugin = new VipHealthshot();
    plugin.OnAllPluginsLoaded(false);
    var retry = plugin.Timers.Single();
    providers["vipcore:core"] = () => null;
    retry.Tick();
    Check(plugin.Timers.Single() == retry, "Waiting for VIPCore accumulated timers");

    var unloaded = new VipHealthshot();
    unloaded.OnAllPluginsLoaded(true);
    var cancelled = unloaded.Timers.Single();
    unloaded.Unload(true);
    var api = new TestApi();
    providers["vipcore:core"] = () => api;
    cancelled.Tick();
    Check(unloaded.Timers.Count == 0 && api.Registrations == 0, "Unloaded module kept waiting for VIPCore");

    retry.Tick();
    retry.Tick();
    Check(plugin.Timers.Count == 0 && api.Registrations == 1 && api.SpawnSubscribers == 1,
        "Late VIPCore was not registered exactly once or the timer stayed active");
    plugin.Unload(false);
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
        Check(pawn.Services!.Gives == 0,
            "Rejected spawn changed equipment");
    }
}

static void NoPawn()
{
    var api = new TestApi();
    Load(api);
    foreach (var target in new[] { 0, -1, int.MinValue })
    {
        var player = NewPlayer();
        var pawn = player.PlayerPawn.Pawn!;
        pawn.WeaponServices!.Ammo[20] = 1;
        api.Value = target;
        api.PlayerSpawn(player);
        Check(player.PlayerPawn.Reads == 0 && pawn.Services!.Gives == 0,
            $"Target {target} touched equipment");
    }

    foreach (var pawn in new CCSPlayerPawn?[]
    {
        null, new() { IsValid = false }, new() { WeaponServices = null }, new() { Services = null }
    })
    {
        var player = new CCSPlayerController();
        player.PlayerPawn.Pawn = pawn;
        api.Value = 2;
        api.PlayerSpawn(player);
        Check(player.PlayerPawn.Reads == 1 && (pawn?.Services?.Gives ?? 0) == 0,
            "Missing entity or services were not skipped");
    }
}

static void Grant()
{
    var api = new TestApi();
    Load(api);
    foreach (var (target, current, expected) in new[] { (1, 0, 1), (2, 0, 2), (2, 1, 1), (2, 2, 0), (1, 2, 0) })
    {
        var player = NewPlayer();
        var pawn = player.PlayerPawn.Pawn!;
        pawn.WeaponServices!.Ammo[20] = (ushort)current;
        api.Value = target;
        api.PlayerSpawn(player);
        Check(pawn.Services!.Gives == expected && pawn.WeaponServices.Ammo[20] == current + expected,
            $"Wrong grant for {target}/{current}");
        Check(player.PlayerPawn.Reads == Math.Max(1, expected) && pawn.ItemServiceReads == expected,
            $"Extra entity or service reads for {target}/{current}");
    }

    Check(api.ValueReads == 5, "Expected one value read per eligible spawn");
}

static void PawnChangesDuringGive()
{
    var api = new TestApi();
    Load(api);
    var player = NewPlayer();
    var firstPawn = player.PlayerPawn.Pawn!;
    var nextPawn = new CCSPlayerPawn();
    firstPawn.Services!.OnGive = () => player.PlayerPawn.Pawn = nextPawn;

    api.PlayerSpawn(player);
    Check(firstPawn.Services.Gives == 1 && nextPawn.Services!.Gives == 1,
        "Second grant reused the first pawn after the native callback");
}

static void LiveSettings()
{
    var api = new TestApi();
    Load(api);
    var player = NewPlayer();
    Action delayedSpawn = () => api.PlayerSpawn(player);
    api.State = FeatureState.Disabled;
    delayedSpawn();
    api.State = FeatureState.Enabled;
    api.CoreEnabled = false;
    delayedSpawn();
    api.CoreEnabled = true;
    api.ActiveVip = false;
    delayedSpawn();
    api.ActiveVip = true;
    api.HasAccess = false;
    delayedSpawn();
    Check(api.ValueReads == 0 && player.PlayerPawn.Reads == 0, "A delayed spawn used obsolete access");

    api.HasAccess = true;
    delayedSpawn();
    Check(player.PlayerPawn.Pawn!.WeaponServices!.Ammo[20] == 2, "Initial group target was ignored");
    var nextSpawn = NewPlayer();
    api.Value = 1;
    api.PlayerSpawn(nextSpawn);
    Check(nextSpawn.PlayerPawn.Pawn!.WeaponServices!.Ammo[20] == 1, "Changed group target was ignored");
}

static void InterruptedGrant()
{
    foreach (var invalidate in new Action<CCSPlayerController>[]
    {
        p => p.PawnIsAlive = false,
        p => p.IsValid = false
    })
    {
        var api = new TestApi();
        Load(api);
        var dead = NewPlayer();
        invalidate(dead);
        api.PlayerSpawn(dead);
        Check(api.ValueReads == 0 && dead.PlayerPawn.Reads == 0, "Ineligible player reached the inventory path");

        var player = NewPlayer();
        var items = player.PlayerPawn.Pawn!.Services!;
        items.OnGive = () => invalidate(player);
        api.PlayerSpawn(player);
        Check(items.Gives == 1, "Grant continued after the first native call invalidated the recipient");
    }
}

static CCSPlayerController NewPlayer()
{
    var player = new CCSPlayerController();
    player.PlayerPawn.Pawn = new CCSPlayerPawn();
    return player;
}

static VipHealthshot Load(TestApi api, bool hotReload = false)
{
    PluginCapability<IVipCoreApi>.Providers["vipcore:core"] = () => api;
    var plugin = new VipHealthshot();
    plugin.OnAllPluginsLoaded(hotReload);
    return plugin;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
