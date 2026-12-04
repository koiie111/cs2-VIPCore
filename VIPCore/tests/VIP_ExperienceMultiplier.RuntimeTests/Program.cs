using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using RanksApi;
using VIP_ExperienceMultiplier;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi.FeatureState;

if (args is ["--measure"])
{
    Measure();
    return;
}

CheckEvents();
CheckLegacy();
CheckLifecycle();
Console.WriteLine("PASS: XP, state notifications, legacy spawn fallback, and subscription lifecycle");

static void CheckEvents()
{
    var vip = new CurrentVip();
    var ranks = new Ranks();
    var player = new CCSPlayerController(0);
    var other = new CCSPlayerController(69) { IsVip = true, Multiplier = 3 };
    var plugin = Load(vip, ranks, player, other);

    Equal("feature key", "exp_multiplier", vip.Registered!.Feature);
    var owner = vip.Registered;
    var duplicate = new VipExperienceMultiplier();
    duplicate.OnAllPluginsLoaded(true);
    Equal("duplicate leaves Ranks subscriber order intact", 1, ranks.Subscribers);
    duplicate.Unload(true);
    Equal("duplicate unload preserves menu owner", owner, vip.Registered);
    Equal("spawn handler removed", 0, vip.SpawnSubscribers);
    Equal("two optional subscriptions", 2, vip.OptionalSubscribers);
    Equal("new ordinary player", 5, ranks.Apply(player, 5));
    Equal("restore online VIP before spawn", 15, ranks.Apply(other, 5));

    player.IsVip = true;
    player.Multiplier = 2.3f;
    vip.LoadPlayer(player);
    Equal("new VIP before spawn", 11, ranks.Apply(player, 5));
    Equal("negative XP", -11, ranks.Apply(player, -5));
    Equal("separate slots", 15, ranks.Apply(other, 5));
    Equal("negative slot", 5, ranks.Apply(new CCSPlayerController(-1), 5));
    Equal("high slot", 5, ranks.Apply(new CCSPlayerController(70), 5));
    plugin.Disconnect(-1);
    plugin.Disconnect(70);

    player.SlotReads = vip.ApiReads = 0;
    Equal("zero XP", 0, ranks.Apply(player, 0));
    Equal("zero XP slot reads", 0, player.SlotReads);
    Equal("nonzero XP", 11, ranks.Apply(player, 5));
    Equal("nonzero XP slot reads", 1, player.SlotReads);
    Equal("XP VIP API reads", 0, vip.ApiReads);

    vip.Select(player, Disabled);
    Equal("menu off", 5, ranks.Apply(player, 5));
    vip.Select(player, Enabled);
    Equal("menu on", 11, ranks.Apply(player, 5));
    vip.SetState(player, "unrelated", Disabled);
    Equal("unrelated API event", 11, ranks.Apply(player, 5));
    vip.SetState(player, "exp_multiplier", Disabled);
    Equal("API off", 5, ranks.Apply(player, 5));
    vip.SetState(player, "exp_multiplier", Enabled);
    Equal("API on", 11, ranks.Apply(player, 5));

    player.Multiplier = 0;
    vip.LoadPlayer(player);
    Equal("explicit zero multiplier", 0, ranks.Apply(player, 5));
    player.Multiplier = -1.5f;
    vip.LoadPlayer(player);
    Equal("negative configured factor", -7, ranks.Apply(player, 5));
    player.Multiplier = 1.5f;
    vip.LoadPlayer(player);
    Equal("group changed", 7, ranks.Apply(player, 5));
    vip.Available = false;
    vip.NotifyAvailability();
    Equal("features disabled", 5, ranks.Apply(player, 5));
    vip.Available = true;
    vip.NotifyAvailability();
    Equal("features re-enabled", 7, ranks.Apply(player, 5));
    vip.CoreEnabled = false;
    vip.NotifyAvailability();
    Equal("core disabled", 5, ranks.Apply(player, 5));
    vip.CoreEnabled = true;
    vip.NotifyAvailability();
    Equal("core re-enabled", 7, ranks.Apply(player, 5));

    player.Multiplier = 2;
    Utilities.Enumerations = 0;
    vip.Reload();
    vip.NotifyAvailability();
    Equal("single reload pass", 1, Utilities.Enumerations);
    Equal("reload changed only value", 10, ranks.Apply(player, 5));
    player.Multiplier = null;
    vip.NotifyAvailability();
    Equal("reload removed access", 5, ranks.Apply(player, 5));

    player.Multiplier = float.PositiveInfinity;
    vip.LoadPlayer(player);
    Equal("non-finite multiplier fallback", 5, ranks.Apply(player, 5));
    vip.BadValue = true;
    vip.LoadPlayer(player);
    Equal("malformed multiplier fallback", 5, ranks.Apply(player, 5));
    vip.BadValue = false;
    player.Multiplier = 2;
    vip.LoadPlayer(player);
    Equal("corrected value", 10, ranks.Apply(player, 5));

    vip.ApiReads = vip.ValueReads = 0;
    for (var index = 0; index < 100; index++) vip.Spawn(player);
    Equal("repeated spawn API reads", 0, vip.ApiReads);
    Equal("repeated spawn value reads", 0, vip.ValueReads);
    vip.RemovePlayer(player);
    Equal("removal while core still holds old VIP record", 5, ranks.Apply(player, 5));
    vip.LoadPlayer(player);
    plugin.Disconnect(0);
    Equal("slot reuse", 5, ranks.Apply(new CCSPlayerController(0), 5));

    var largeXp = 16_777_217;
    Equal("preserve float conversion at 2^24", 16_777_216, ranks.Apply(player, largeXp));
    Equal("preserve negative float conversion", -16_777_216, ranks.Apply(player, -largeXp));
    plugin.Unload(true);
}

static void CheckLegacy()
{
    var vip = new ReloadVip();
    var player = new CCSPlayerController(5) { IsVip = true, Multiplier = 2 };
    var ranks = new Ranks();
    var plugin = Load(vip, ranks, player);
    Equal("legacy spawn subscription", 1, vip.SpawnSubscribers);
    Equal("legacy reload subscription", 1, vip.ReloadSubscribers);
    player.Multiplier = 3;
    vip.Reload();
    Equal("legacy reload", 15, ranks.Apply(player, 5));
    player.Multiplier = 4;
    vip.Spawn(player);
    Equal("legacy spawn refresh", 20, ranks.Apply(player, 5));
    player.Multiplier = null;
    vip.Spawn(player);
    Equal("legacy access reset", 5, ranks.Apply(player, 5));
    plugin.Unload(true);
    Equal("legacy cleanup", 0, vip.Subscribers + vip.ReloadSubscribers);
}

static void CheckLifecycle()
{
    var vip = new CurrentVip();
    var ranks = new Ranks();
    PluginCapability<IVipCoreApi>.ThrowWhenMissing = true;
    Configure(null, ranks);
    var missingVip = new VipExperienceMultiplier();
    missingVip.OnAllPluginsLoaded(false);
    missingVip.OnAllPluginsLoaded(false);
    missingVip.Unload(false);
    Equal("missing VIP warned once", 1, missingVip.Logger.Warnings);
    Equal("missing VIP leaves ranks alone", 0, ranks.Subscribers);

    Configure(vip, null);
    var missingRanks = new VipExperienceMultiplier();
    missingRanks.OnAllPluginsLoaded(false);
    missingRanks.Unload(false);
    Equal("missing Ranks leaves VIP alone", 0, vip.Subscribers + vip.OptionalSubscribers);
    Equal("missing Ranks warning", 1, missingRanks.Logger.Warnings);

    Configure(vip, ranks);
    var plugin = new VipExperienceMultiplier();
    vip.FailRegistration = true;
    try
    {
        plugin.OnAllPluginsLoaded(false);
        throw new Exception("Expected registration failure");
    }
    catch (InvalidOperationException)
    {
        CheckUnloaded(plugin, vip, ranks);
    }

    vip.FailRegistration = false;

    plugin.FailListenerRegistration = true;
    try
    {
        plugin.OnAllPluginsLoaded(false);
        throw new Exception("Expected listener registration failure");
    }
    catch (InvalidOperationException)
    {
        CheckUnloaded(plugin, vip, ranks);
    }
    plugin.FailListenerRegistration = false;

    Utilities.Enumerations = 0;
    plugin.OnAllPluginsLoaded(false);
    plugin.Unload(true);
    Server.RunWorldUpdate();
    Equal("queued restore ignored after unload", 0, Utilities.Enumerations);
    CheckUnloaded(plugin, vip, ranks);

    Func<CCSPlayerController, int, int?> before = (_, _) => 123;
    Func<CCSPlayerController, int, int?> after = (_, _) => 456;
    var player = new CCSPlayerController(3) { IsVip = true, Multiplier = 2 };
    Utilities.Players = [player];
    plugin = new VipExperienceMultiplier();
    plugin.OnAllPluginsLoaded(true);
    Equal("first XP in the hot-load frame", 10, ranks.Apply(player, 5));
    plugin.Unload(true);
    for (var cycle = 0; cycle < 3; cycle++)
    {
        ranks.PlayerExperienceChanged += before;
        player.State = Enabled;
        plugin = Load(vip, ranks, player);
        plugin.OnAllPluginsLoaded(true);
        Equal("one module ranks subscription", 2, ranks.Subscribers);
        Equal("one disconnect subscription", 1, plugin.DisconnectSubscribers);
        Equal("one pair of core subscriptions", 2, vip.Subscribers);
        Equal("module follows earlier subscriber", 10, ranks.Apply(player, 5));
        ranks.PlayerExperienceChanged += after;
        vip.Select(player, Disabled);
        vip.Select(player, Enabled);
        Equal("later subscriber still wins", 456, ranks.Apply(player, 5));
        ranks.PlayerExperienceChanged -= after;
        plugin.Unload(true);
        plugin.Unload(true);
        Equal("external subscriber remains", 123, ranks.Apply(player, 5));
        ranks.PlayerExperienceChanged -= before;
        CheckUnloaded(plugin, vip, ranks);
    }
}

static void CheckUnloaded(VipExperienceMultiplier plugin, CurrentVip vip, Ranks ranks)
{
    Equal("feature removed", true, vip.Registered is null);
    Equal("all module subscriptions removed", 0,
        vip.Subscribers + vip.OptionalSubscribers + ranks.Subscribers + plugin.DisconnectSubscribers);
}

static void Measure()
{
    const int iterations = 100_000;
    var vip = new CurrentVip();
    var ranks = new Ranks();
    var player = new CCSPlayerController(5) { IsVip = true, Multiplier = 2 };
    var plugin = Load(vip, ranks, player);

    Run("zero XP", () => ranks.Apply(player, 0));
    Run("nonzero XP", () => ranks.Apply(player, 5));
    Run("VIP spawn", () => vip.Spawn(player));
    plugin.Unload(false);

    void Run(string name, Action action)
    {
        for (var index = 0; index < iterations; index++) action();
        player.SlotReads = vip.ApiReads = vip.ValueReads = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < iterations; index++) action();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"{plugin.ModuleVersion}, {name}, {iterations} calls: slot={player.SlotReads}, " +
            $"VIP API={vip.ApiReads}, values={vip.ValueReads}, allocated={allocated} B");
    }
}

static VipExperienceMultiplier Load(LegacyVip vip, Ranks ranks, params CCSPlayerController[] players)
{
    Configure(vip, ranks);
    Utilities.Players = players;
    var plugin = new VipExperienceMultiplier();
    plugin.OnAllPluginsLoaded(true);
    Server.RunWorldUpdate();
    return plugin;
}

static void Configure(IVipCoreApi? vip, IRanksApi? ranks)
{
    PluginCapability<IVipCoreApi>.Provider = vip;
    PluginCapability<IRanksApi>.Provider = ranks;
}

static void Equal<T>(string name, T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"{name}: expected {expected}, got {actual}");
}
