using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VIP_Fov;
using VipCoreApi;

if (args is ["--measure"])
{
    Measure();
    return;
}

(Action Run, string Name)[] tests =
[
    (DefaultCookie, "default cookie and repeated spawn"),
    (ExistingCookie, "old JSON and managed cookie, external field reset"),
    (Menu, "menu order, controller, disable, reconnect, custom values and zero"),
    (Access, "access changes and VIP loss during spawn delay"),
    (StaleMenu, "open menu after group change, option removal, forced disable or VIP removal"),
    (GroupOptions, "authorized cookie owner, group options and live config reload"),
    (Disconnect, "slot reuse and lazy initialization"),
    (Lifecycle, "duplicate load, missing API, partial failure, and stale menu")
];

foreach (var (run, name) in tests)
{
    run();
    Console.WriteLine($"PASS {name}");
}

static void DefaultCookie()
{
    var (api, _, player) = Start();
    api.Load(player);
    api.Spawn(player);
    Equal(90u, player.DesiredFOV);
    Equal(90u, api.Cookies[1]);
    Equal(1, api.CookieWrites);
    var steamReads = player.SteamIdReads;
    RepeatSpawn(api, player);
    Equal(1, api.CookieReads);
    Equal(1, api.CookieWrites);
    Equal(1, api.VipChecks);
    Equal(steamReads, player.SteamIdReads);
}

static void ExistingCookie()
{
    var (api, _, player) = Start();
    api.Cookies[1] = JsonSerializer.SerializeToElement(120);
    api.Load(player);
    api.Spawn(player);
    Equal(120u, player.DesiredFOV);
    Equal(1, player.NetworkMarks);
    Equal(0, api.CookieWrites);
    player.DesiredFOV = 90;
    api.Spawn(player);
    Equal(120u, player.DesiredFOV);
    Equal(2, player.NetworkMarks);
    api.Cookies[1] = 137u;
    api.Load(player);
    api.Spawn(player);
    Equal(137u, player.DesiredFOV);
    Equal(0, api.CookieWrites);
}

static void Menu()
{
    var (api, plugin, player) = Start();
    var menu = api.OpenMenu(player);
    Equal(player, menu.Owner);
    Equal("fov.Disable,80,120,137,0", string.Join(",", menu.Options.Select(option => option.Text)));
    Equal(true, menu.Options[0].Disabled);
    menu.Select("120", player);
    Equal(120u, player.DesiredFOV);
    Equal(120u, api.Cookies[1]);
    Equal("fov.On 120", player.Chat[^1]);

    plugin.Disconnect(player.Slot);
    var nextConnection = new CCSPlayerController(player.Slot, 1);
    api.Spawn(nextConnection);
    Equal(120u, nextConnection.DesiredFOV);
    menu = api.OpenMenu(nextConnection);
    Equal(true, menu.Options.Single(option => option.Text == "120").Disabled);
    menu.Select("fov.Disable", nextConnection);
    Equal(90u, nextConnection.DesiredFOV);
    Equal(90u, api.Cookies[1]);
    Equal("fov.Off", nextConnection.Chat[^1]);

    api.OpenMenu(nextConnection).Select("137", nextConnection);
    Equal(137u, nextConnection.DesiredFOV);
    api.OpenMenu(nextConnection).Select("0", nextConnection);
    var writes = api.CookieWrites;
    api.Spawn(nextConnection);
    Equal(0u, nextConnection.DesiredFOV);
    Equal(0u, api.Cookies[1]);
    Equal(writes, api.CookieWrites);
    api.Load(nextConnection);
    api.Spawn(nextConnection);
    Equal(90u, nextConnection.DesiredFOV);
    Equal(writes + 1, api.CookieWrites);

    var callbackPlayer = new CCSPlayerController(3, 5);
    api.OpenMenu(nextConnection).Select("120", callbackPlayer);
    Equal(120u, callbackPlayer.DesiredFOV);
    Equal(120u, api.Cookies[5]);
    Equal("fov.On 120", callbackPlayer.Chat[^1]);
    Equal(90u, nextConnection.DesiredFOV);

    var (withoutCookie, _, newPlayer) = Start();
    withoutCookie.OpenMenu(newPlayer).Select("0", newPlayer);
    Equal(0u, withoutCookie.Cookies[1]);
    Equal(1, withoutCookie.CookieWrites);
}

static void Access()
{
    foreach (var forcedDisabled in new[] { false, true })
    {
        var (api, _, player) = Start();
        api.Cookies[1] = 120u;
        api.Load(player);
        api.Spawn(player);
        api.Access = forcedDisabled;
        api.ForcedDisabled = forcedDisabled;
        RepeatSpawn(api, player);
        Equal(90u, player.DesiredFOV);
        Equal(90u, api.Cookies[1]);
        Equal(1, api.CookieWrites);
    }

    var (delayed, _, delayedPlayer) = Start();
    delayed.Cookies[1] = 120u;
    delayed.Load(delayedPlayer);
    delayed.ActiveVip = false;
    delayedPlayer.DesiredFOV = 120;
    delayed.Spawn(delayedPlayer);
    Equal(90u, delayedPlayer.DesiredFOV);
    Equal(120u, delayed.Cookies[1]);
    Equal(0, delayed.CookieWrites);
    delayed.ActiveVip = true;
    delayed.Spawn(delayedPlayer);
    Equal(120u, delayedPlayer.DesiredFOV);
    delayed.Access = false;
    delayed.Spawn(delayedPlayer);
    Equal(90u, delayed.Cookies[1]);
    Equal(1, delayed.CookieWrites);
}

static void StaleMenu()
{
    var (api, _, player) = Start();
    api.Cookies[1] = 120u;
    api.Spawn(player);
    var menu = api.OpenMenu(player);
    api.Options.Remove(137);
    menu.Select("137", player);
    api.Access = false;
    menu.Select("80", player);
    api.Access = true;
    api.ForcedDisabled = true;
    menu.Select("80", player);
    Equal(120u, player.DesiredFOV);
    Equal(1, player.NetworkMarks);

    api.Remove(player);
    api.ActiveVip = false;
    api.ForcedDisabled = false;
    menu.Select("80", player);
    Equal(90u, player.DesiredFOV);
    Equal(2, player.NetworkMarks);
    Equal(120u, api.Cookies[1]);
    Equal(0, api.CookieWrites);
    Equal(0, player.Chat.Count);
}

static void Disconnect()
{
    var (api, plugin, player) = Start();
    api.Cookies[1] = 120u;
    api.Cookies[2] = 80u;
    api.Spawn(player);
    Equal(120u, player.DesiredFOV);

    var before = (api.CookieReads, api.CookieWrites, api.VipChecks, player.SteamIdReads, player.NetworkMarks);
    plugin.Disconnect(player.Slot);
    Equal(before, (api.CookieReads, api.CookieWrites, api.VipChecks, player.SteamIdReads, player.NetworkMarks));

    var next = new CCSPlayerController(player.Slot, 2);
    Equal(true, api.OpenMenu(next).Options.Single(option => option.Text == "80").Disabled);
    api.Spawn(next);
    Equal(80u, next.DesiredFOV);
}

static void GroupOptions()
{
    var (api, plugin, _) = Start();
    var player = new CCSPlayerController(2, 1) { AuthorizedSteamID = new(7) };
    api.Cookies[1] = 80u;
    api.Cookies[7] = 120u;
    RepeatSpawn(api, player);
    Equal(120u, player.DesiredFOV);
    Equal(1, api.OptionReads);
    api.Options.Remove(120);
    plugin.ReloadConfig();
    RepeatSpawn(api, player);
    Equal(90u, player.DesiredFOV);
    Equal(2, api.OptionReads);
    Equal(120u, api.Cookies[7]);
    api.Options.Add(120);
    api.Load(player);
    api.Spawn(player);
    Equal(120u, player.DesiredFOV);
    api.OpenMenu(player).Select("137", player);
    Equal(137u, api.Cookies[7]);
    Equal(80u, api.Cookies[1]);
}

static void Lifecycle()
{
    PluginCapability<IVipCoreApi>.Providers.Clear();
    var plugin = new VipFov();
    plugin.OnAllPluginsLoaded(false);
    plugin.Unload(false);
    Equal(0, plugin.ListenerCount);
    PluginCapability<IVipCoreApi>.Providers["vipcore:core"] = () => null;
    plugin.OnAllPluginsLoaded(true);
    Equal(0, plugin.ListenerCount);

    var api = new TestApi { FailRegistration = true };
    PluginCapability<IVipCoreApi>.Providers["vipcore:core"] = () => api;
    try
    {
        plugin.OnAllPluginsLoaded(true);
        throw new Exception("Expected partial registration to fail.");
    }
    catch (InvalidOperationException exception) when (exception.Message == "Registration failed.") { }
    Equal((0, 0, 0), api.Subscribers);
    Equal<VipFeatureBase?>(null, api.Registered);
    Equal(0, plugin.ListenerCount);

    api.FailRegistration = false;
    var player = new CCSPlayerController(2, 1);
    for (var cycle = 0; cycle < 3; cycle++)
    {
        plugin.OnAllPluginsLoaded(true);
        plugin.OnAllPluginsLoaded(true);
        var duplicate = new VipFov();
        duplicate.OnAllPluginsLoaded(true);
        duplicate.Unload(true);
        Equal((1, 1, 1), api.Subscribers);
        Equal(true, plugin.ListensForReload);
        Equal(1, plugin.ListenerCount);

        var feature = api.Registered!;
        var menu = api.OpenMenu(player);
        plugin.Unload(true);
        plugin.Unload(true);
        Equal((0, 0, 0), api.Subscribers);
        Equal(false, plugin.ListensForReload);
        Equal<VipFeatureBase?>(null, api.Registered);
        Equal(0, plugin.ListenerCount);
        var before = (api.CookieWrites, player.NetworkMarks, player.Chat.Count, api.SpawnCalls);
        menu.Select("120", player);
        feature.OnSelectItem(player, IVipCoreApi.FeatureState.Enabled);
        api.Spawn(player);
        Equal(before, (api.CookieWrites, player.NetworkMarks, player.Chat.Count, api.SpawnCalls));
    }
}

static void Measure()
{
    foreach (var scenario in new[] { "repeated", "external-field-reset", "access-loss", "after-three-reloads" })
    {
        var (api, plugin, player) = Start();
        api.Cookies[1] = 120u;
        api.Load(player);
        api.Spawn(player);
        if (scenario == "after-three-reloads")
        {
            for (var reload = 0; reload < 3; reload++)
            {
                plugin.Unload(true);
                plugin = new VipFov();
                plugin.OnAllPluginsLoaded(true);
            }
            api.Load(player);
        }

        var before = (api.SpawnCalls, api.CookieWrites, player.NetworkMarks);
        if (scenario == "access-loss") api.Access = false;
        for (var spawn = 0; spawn < 100; spawn++)
        {
            if (scenario == "external-field-reset") player.DesiredFOV = 90;
            api.Spawn(player);
        }

        Console.WriteLine($"{plugin.ModuleVersion},{scenario},{api.SpawnCalls - before.SpawnCalls}," +
            $"{api.CookieWrites - before.CookieWrites},{player.NetworkMarks - before.NetworkMarks}");
    }
}

static (TestApi Api, VipFov Plugin, CCSPlayerController Player) Start()
{
    var api = new TestApi();
    PluginCapability<IVipCoreApi>.Providers["vipcore:core"] = () => api;
    var plugin = new VipFov();
    plugin.OnAllPluginsLoaded(false);
    return (api, plugin, new CCSPlayerController(2, 1));
}

static void RepeatSpawn(TestApi api, CCSPlayerController player)
{
    for (var spawn = 0; spawn < 100; spawn++) api.Spawn(player);
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}, got {actual}.");
}
