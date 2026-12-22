using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using CS2_SimpleAdminApi;
using VIP_Tag;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

var baseline = args.Contains("--baseline");
var benchmark = args.Contains("--bench");
var root = Path.Combine(Path.GetTempPath(), "vip-tag-test-" + Guid.NewGuid());
Directory.CreateDirectory(root);
try
{
    var simple = new SimpleAdmin();
    var iks = new IksAdminApi.Api();
    var core = new ReloadableCore();
    var player = new CCSPlayerController { SteamID = 1, Team = CsTeam.Terrorist };
    var peer = new CCSPlayerController { SteamID = 2, Team = CsTeam.Terrorist };
    var opponent = new CCSPlayerController { SteamID = 3, Team = CsTeam.CounterTerrorist };
    Utilities.Slots[0] = player;
    Utilities.Slots[1] = peer;
    Utilities.Slots[2] = opponent;
    var file = Path.Combine(root, "addons", "counterstrikesharp", "plugins", "AdminPlus", "communication_data.json");
    var timestamp = DateTime.UtcNow.AddMinutes(-1);
    void WriteFile(string text, bool preserveTimestamp = false)
    {
        if (!preserveTimestamp) timestamp = timestamp.AddSeconds(1);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        File.SetLastWriteTimeUtc(file, timestamp);
    }

    // Installed AdminPlus may create its first data file after Tag registers.
    if (!baseline && !benchmark) Directory.CreateDirectory(Path.GetDirectoryName(file)!);

    var plugin = new VIPTag { ModuleDirectory = root };
    if (!baseline && !benchmark)
    {
        var stopped = new VIPTag { ModuleDirectory = root };
        stopped.Load(false);
        Server.Drain();
        var timer = stopped.Timers.Single();
        stopped.Unload(false);
        timer.Callback();
        Check(timer.Killed && stopped.Commands.Count == 0, "missing provider and unload");
        plugin.Load(false);
        Server.Drain();
        Check(plugin.Timers.Count == 1, "provider retry");
    }

    PluginCapability<IVipCoreApi>.Providers.Add("vipcore:core", core);
    PluginCapability<ICS2_SimpleAdminApi>.Providers.Add("simpleadmin:api", simple);
    PluginCapability<IksAdminApi.IIksAdminApi>.Providers.Add("iksadmin:core", iks);
    plugin.OnAllPluginsLoaded(false);
    if (plugin.Timers.Count == 0) plugin.Load(false);
    Server.Drain();
    Check(plugin.Commands.Count == 2 && core.Features.Count == 3, "one registration");
    Check(Server.Reloads == (baseline ? 3 : 0), "online state recovery on current core");
    if (!baseline) core.Reload();

    var global = new CommandInfo(" привет");
    var trigger = new CommandInfo("  ::команда");
    HookResult Say(bool team = false, CommandInfo? text = null) =>
        plugin.Commands[team ? "say_team" : "say"](player, text ?? global);
    if (!baseline && !benchmark)
    {
        Check(Say() == HookResult.Continue && Server.Broadcast == null, "pending AdminPlus file uses native chat");
        WriteFile("[]");
        Check(Say() == HookResult.Handled, "late AdminPlus file");
        WriteFile("[broken");
        Server.Broadcast = null;
        Check(Say(true) == HookResult.Continue && player.Chat == null, "unreadable AdminPlus defers to native team chat");
        WriteFile("[]", preserveTimestamp: true);
        core.Reload();
    }
    core.SetPlayerCookie(1, "4ill_tag_color", "teamcolor");
    core.SetPlayerCookie(1, "4ill_tag_message_color", "blue");
    var expected = $" {ChatColors.Gold}[P] {ChatColors.Gold}Тестер{ChatColors.Default}: {ChatColors.Blue} привет";
    var before = core.Reads;
    Check(Say() == HookResult.Handled && Server.Broadcast == expected, "premium output bytes");
    Check(core.Reads - before == 3, "cold values");
    before = core.Reads;
    Check(Say() == HookResult.Handled && Server.Broadcast == expected && core.Reads - before == (baseline ? 3 : 0),
        "warm values and output bytes");
    Check(Say(text: trigger) == HookResult.Continue && Say(text: new("  ")) == HookResult.Continue, "triggers and empty");
    before = player.TeamReads;
    Check(Say(true) == HookResult.Handled && player.Chat == expected && peer.Chat == expected && opponent.Chat == null,
        "exact team recipients");
    if (!baseline) Check(player.TeamReads - before == 1, "single sender team read");
    if (!baseline && !benchmark)
    {
        foreach (bool team in new[] { false, true })
        {
            foreach (string message in new[] {
                "alexander.kaplin", "site . ru", "https://4ill.ru/shop",
                "https://www.4ill.ru", "go PANEL.4ILL.RU/path", "example.com123",
                "https://store.steampowered.com/app/730", "https://steamcommunity.com/id/test",
                "t.me/4ill", "discord.gg/test", "https://vk.com/4ill", "youtu.be/example" })
            {
                Server.Broadcast = player.Chat = peer.Chat = null;
                Check(Say(team, new(message)) == HookResult.Handled
                    && (team ? peer.Chat : Server.Broadcast)?.EndsWith(message, StringComparison.Ordinal) == true,
                    $"allowed VIP chat ({team}): {message}");
            }

            foreach (string message in new[] {
                "site.ru", "пример.рф", "xn--e1afmkfd.xn--p1ai", "site.ru now",
                "4ill.ru.site.ru", "fake4ill.ru", "4ill.ru and site.ru",
                "steamcommunity.com.site.ru", "fakesteamcommunity.com", "t.me/4ill and site.ru" })
            {
                Server.Broadcast = player.Chat = peer.Chat = null;
                Check(Say(team, new(message)) == HookResult.Handled
                    && Server.Broadcast == null && peer.Chat == null
                    && player.Chat?.Contains("Эта ссылка не входит в список разрешённых", StringComparison.Ordinal) == true,
                    $"blocked VIP chat ({team}): {message}");
            }
        }
    }

    peer.Connected = PlayerConnectedState.Disconnected;
    peer.Chat = null;
    Check(Say(true) == HookResult.Handled && peer.Chat == null, "disconnected peer");
    player.Team = CsTeam.CounterTerrorist;
    Check(Say(true) == HookResult.Handled && opponent.Chat?.StartsWith($" {ChatColors.Blue}[P]", StringComparison.Ordinal) == true,
        "team changed before command");
    player.Team = CsTeam.Spectator;
    var spectator = new CCSPlayerController { SteamID = 4, Team = CsTeam.Spectator };
    Utilities.Slots[1] = spectator;
    Utilities.Slots[3] = new CCSPlayerController { SteamID = 5, IsBot = true, Team = CsTeam.Spectator };
    Check(Say(true) == HookResult.Handled && spectator.Chat != null && Utilities.Slots[3]!.Chat == null,
        "spectator, reused slot and bot");
    player.Team = CsTeam.Terrorist;

    core.Features["TagColor"].OnSelectItem(player, FeatureState.Enabled);
    var menu = core.Menu!;
    Check(menu.Options.Keys.SequenceEqual(["По умолчанию", "Цвет команды", "Красный"]), "menu order and duplicates");
    menu.Options["По умолчанию"](player, null);
    Check(Say() == HookResult.Handled && Server.Broadcast!.StartsWith($" {ChatColors.Green}[P]", StringComparison.Ordinal)
        && Server.Broadcast.Contains($": {ChatColors.Blue}", StringComparison.Ordinal), "independent reset");
    core.Features["TagMessageColor"].OnSelectItem(player, FeatureState.Enabled);
    core.Menu!.Options["По умолчанию"](player, null);
    Check(Say() == HookResult.Handled && Server.Broadcast!.Contains($": {ChatColors.Grey}", StringComparison.Ordinal),
        "message reset");
    player.Group = "VIP";
    menu.Options["Красный"](player, null);
    Check(core.GetPlayerCookie<string>(1, "4ill_tag_color") == "" && Say() == HookResult.Handled &&
        Server.Broadcast!.Contains("[V]", StringComparison.Ordinal), "downgrade and stale menu");
    core.Disabled = true;
    Check(Say() == HookResult.Continue, "forced disabled");
    core.Disabled = false;
    core.State = FeatureState.Disabled;
    Check(Say() == HookResult.Continue, "tag toggle disabled");
    core.State = FeatureState.Enabled;
    player.Group = "GUEST";
    Check(Say() == HookResult.Continue, "guest");
    player.Group = "PREMIUM";
    core.Premium = core.Premium.Replace("[P]", "[N]");
    core.TagPalette = """["red"]""";
    core.SetPlayerCookie(1, "4ill_tag_color", "teamcolor");
    core.Reload();
    menu.Options["Цвет команды"](player, null);
    Check(Say() == HookResult.Handled && Server.Broadcast!.StartsWith($" {ChatColors.Green}[N]", StringComparison.Ordinal),
        "same-group reload and removed palette value");

    core.Spawn(player);
    Check(player.Clan == "P" && player.ClanWrites == 1, "first spawn");
    core.Spawn(player);
    Check(player.ClanWrites == (baseline ? 2 : 1), "unchanged spawn");
    player.Clan = "external";
    core.Spawn(player);
    Check(player.Clan == "P", "restore externally changed clan");
    core.State = FeatureState.Disabled;
    core.Features["Tag"].OnSelectItem(player, core.State);
    Check(player.Clan == "", "toggle clears clan");
    core.State = FeatureState.Enabled;
    core.Spawn(player);

    if (!baseline && !benchmark)
    {
        var dirty = Utilities.Dirty;
        core.Spawn(player);
        Check(dirty == Utilities.Dirty, "no dirty mark on unchanged spawn");
        core.GlobalEnabled = false;
        core.NotifyAvailability();
        Server.Drain();
        Check(player.Clan == "" && Say() == HookResult.Continue, "disable core with VIP record present");
        menu.Options["По умолчанию"](player, null);
        Check(core.GetPlayerCookie<string>(1, "4ill_tag_color") == "teamcolor", "disabled core ignores old menu");
        core.GlobalEnabled = true;
        core.NotifyAvailability();
        Server.Drain();
        Check(player.Clan == "P", "reenable without respawn");
        core.Remove(player);
        Check(player.Clan == "", "VIP removal before core deletes the record");
        core.LoadPlayer(player);
        player.Clan = "other plugin";
        core.Remove(player);
        Check(player.Clan == "other plugin", "removal preserves another plugin's clan");
        core.LoadPlayer(player);
        simple.Ready = false;
        Server.Broadcast = null;
        Check(Say() == HookResult.Handled && Server.Broadcast == null, "pending moderation session");
        simple.Ready = true;
        simple.OnlineTime = true;
        simple.Status[PenaltyType.Gag] = [(DateTime.UtcNow.AddDays(-1), 5, false)];
        Check(Say(true) == HookResult.Handled && !simple.LastAllowed, "unspent online-time gag");
        simple.OnlineTime = false;
        simple.Status.Clear();
    }

    simple.Status[PenaltyType.Mute] = [(DateTime.MinValue, 0, false)];
    Check(Say() == HookResult.Handled && Server.Broadcast != null, "voice mute");
    foreach (var type in new[] { PenaltyType.Gag, PenaltyType.Silence })
    {
        simple.Status[type] = [(DateTime.UtcNow.AddMinutes(-1), 1, false), (DateTime.MinValue, 1, true)];
        Server.Broadcast = null;
        Check(Say() == HookResult.Handled && Server.Broadcast != null, "expired or passed penalty");
        simple.Status[type] = [(DateTime.MinValue, 0, false)];
        Server.Broadcast = null;
        Check(Say() == HookResult.Handled && Server.Broadcast == null, "active penalty");
        simple.Status.Remove(type);
        Check(Say() == HookResult.Handled && Server.Broadcast != null, "instant removal");
    }

    if (!baseline)
    {
        var comm = new IksAdminApi.PlayerComm { SteamId = "1", MuteType = 1 };
        iks.Comms.Add(comm);
        Server.Broadcast = null;
        Check(Say() == HookResult.Handled && Server.Broadcast == null, "registered Iks controller API");
        comm.IsExpired = true;
        Check(Say() == HookResult.Handled && Server.Broadcast != null, "Iks expired");
        comm.IsExpired = false;
        comm.MuteType = 2;
        Server.Broadcast = null;
        Check(Say() == HookResult.Handled && Server.Broadcast == null, "Iks silence");
        comm.IsUnbanned = true;
        Check(Say() == HookResult.Handled && Server.Broadcast != null, "Iks unbanned");
        iks.Comms.Clear();
    }

    var admin = new AdminPlusGagReader(file);
    string Gag(DateTime end, int duration = 1) =>
        JsonSerializer.Serialize(new { SteamID = 1UL, Type = "GAG", Duration = duration, EndTime = end });
    var soon = DateTime.Now.AddMilliseconds(350);
    WriteFile($"[{Gag(soon)},{Gag(DateTime.Now.AddMinutes(-1))}]");
    Check(admin.IsGagged(1), "multiple timed gags");
    if (!baseline && !benchmark)
    {
        Check(SpinWait.SpinUntil(() => !admin.IsGagged(1), 1500), "expiration without a write");
        WriteFile($"[{Gag(DateTime.MinValue, 0)}]");
        Check(admin.IsGagged(1), "permanent gag");
        core.Premium = core.Premium.Replace("[N]", "");
        core.Reload();
        Server.Broadcast = null;
        Check(Say() == HookResult.Handled && Server.Broadcast == null, "AdminPlus gag with empty tag");
        WriteFile("[broken");
        Check(admin.IsGagged(1), "keep last valid data");
        WriteFile("[]", preserveTimestamp: true);
        Check(!admin.IsGagged(1), "retry same failed timestamp");
        Check(Say() == HookResult.Continue, "AdminPlus un-gag with empty tag");
        WriteFile($"[{Gag(DateTime.MinValue, 0)}]");
        Check(admin.IsGagged(1), "permanent before delete");
        File.Delete(file);
        Check(!admin.IsGagged(1), "deleted");
        WriteFile($"[{Gag(DateTime.MinValue, 0)}]", preserveTimestamp: true);
        Check(admin.IsGagged(1), "recreated with same timestamp");
    }

    if (benchmark)
    {
        Measure("premium cold config", () => { core.Reload(); Say(); }, 200);
        core.TagPalette = """["teamcolor"]""";
        core.SetPlayerCookie(1, "4ill_tag_message_color", "blue");
        core.Reload();
        Measure("premium warm", () => Say());
        player.Group = "VIP";
        Measure("vip warm", () => Say());
        player.Group = "GUEST";
        Measure("guest", () => Say());
        player.Group = "PREMIUM";
        Measure("trigger", () => Say(text: trigger));
        simple.Status[PenaltyType.Gag] = [(DateTime.MinValue, 0, false)];
        Measure("gagged", () => Say());
        simple.Status.Remove(PenaltyType.Gag);
        Measure("spawn unchanged", () => core.Spawn(player));
        foreach (var count in new[] { 1, 24, 64 })
        {
            for (var slot = 1; slot < Utilities.Slots.Length; slot++)
                Utilities.Slots[slot] = slot < count
                    ? new CCSPlayerController { SteamID = (ulong)slot + 1, Team = player.Team }
                    : null;
            Measure($"say_team {count}", () => Say(true));
        }
        WriteFile("[]");
        Measure("adminplus unchanged", () => admin.IsGagged(1));
        Measure("adminplus reparse", () => admin.IsGagged(1), 20,
            () => WriteFile($"[{Gag(DateTime.MinValue, 0)}]"));
    }

    plugin.Unload(true);
    Check(core.Features.Count == 0 && core.Subscribers == 0, "detach events");
    if (!baseline)
    {
        menu.Options["По умолчанию"](player, null);
        Check(core.GetPlayerCookie<string>(1, "4ill_tag_color") == "teamcolor", "unloaded palette ignores old menu");
        Check(core.ConfigSubscribers == 0, "detach config and availability events");
        var legacy = new Core { State = FeatureState.NoAccess };
        PluginCapability<IVipCoreApi>.Providers["vipcore:core"] = legacy;
        PluginCapability<ICS2_SimpleAdminApi>.Providers.Clear();
        PluginCapability<IksAdminApi.IIksAdminApi>.Providers.Clear();
        Array.Clear(Utilities.Slots, 1, Utilities.Slots.Length - 1);
        player.Group = "PREMIUM";
        var legacyPlugin = new VIPTag { ModuleDirectory = root + "-no-admin" };
        legacyPlugin.Load(true);
        Server.Drain();
        legacyPlugin.OnAllPluginsLoaded(true);
        Check(Server.Reloads == 1, "legacy restoration once per online player");
        legacy.State = FeatureState.Enabled;
        var say = legacyPlugin.Commands["say"];
        Check(say(player, global) == HookResult.Handled && Server.Broadcast!.Contains("[P]"), "legacy configuration");
        legacy.Premium = legacy.Premium.Replace("[P]", "[L]");
        Check(say(player, global) == HookResult.Handled && Server.Broadcast!.Contains("[L]"), "legacy has no stale cache");
        legacy.Premium = legacy.Premium.Replace("[L]", "");
        Check(say(player, global) == HookResult.Continue, "empty tag continues");
        legacyPlugin.Unload(true);
        Check(legacy.Subscribers == 0, "legacy unload");

        var oldAdmin = DispatchProxy.Create<ICS2_SimpleAdminApi, LegacyAdminProxy>();
        PluginCapability<ICS2_SimpleAdminApi>.Providers["simpleadmin:api"] = oldAdmin;
        var proxy = (LegacyAdminProxy)(object)oldAdmin;
        legacy.Premium = new Core().Premium;
        var oldAdminPlugin = new VIPTag { ModuleDirectory = root + "-no-admin" };
        oldAdminPlugin.OnAllPluginsLoaded(false);
        say = oldAdminPlugin.Commands["say"];
        Server.Broadcast = null;
        Check(say(player, global) == HookResult.Handled && Server.Broadcast != null, "legacy moderation plain chat");
        proxy.Status[PenaltyType.Gag] = [(DateTime.MinValue, 5, false)];
        Server.Broadcast = null;
        Check(say(player, global) == HookResult.Continue && Server.Broadcast == null, "legacy moderation owns timed gag");
        proxy.Throws = true;
        Check(say(player, global) == HookResult.Continue && Server.Broadcast == null, "moderation read failed");
        oldAdminPlugin.Unload(true);
        Server.Drain();
    }

    Console.WriteLine("PASS");
}
finally
{
    Directory.Delete(root, recursive: true);
}

static void Check(bool success, string scenario)
{
    if (!success) throw new InvalidOperationException(scenario);
}

static void Measure(string name, Action operation, int iterations = 2000, Action? setup = null)
{
    var samples = new double[11];
    double allocated = 0;
    for (var warm = 0; warm < 1500 && setup == null; warm++) operation();
    for (var sample = 0; sample < samples.Length; sample++)
    {
        long elapsed = 0;
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            setup?.Invoke();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            operation();
            elapsed += Stopwatch.GetTimestamp() - start;
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        samples[sample] = elapsed * 1_000_000.0 / Stopwatch.Frequency / iterations;
    }

    Array.Sort(samples);
    Console.WriteLine(FormattableString.Invariant(
        $"{name,-25} {samples[5],8:F3} us median  {samples[^1],8:F3} us p95  {allocated / (samples.Length * iterations),8:F1} B/op"));
}

public class Core : IVipCoreApi
{
    public readonly Dictionary<string, VipFeatureBase> Features = new();
    public readonly Dictionary<(ulong, string), object?> Cookies = new();
    public event Action? OnCoreReady;
    public event Action<CCSPlayerController>? OnPlayerSpawn;
    public event Action<CCSPlayerController, string>? PlayerLoaded;
    public event Action<CCSPlayerController, string>? PlayerRemoved;
    public int Subscribers => (OnCoreReady?.GetInvocationList().Length ?? 0)
        + (OnPlayerSpawn?.GetInvocationList().Length ?? 0) + (PlayerLoaded?.GetInvocationList().Length ?? 0)
        + (PlayerRemoved?.GetInvocationList().Length ?? 0);
    public void Spawn(CCSPlayerController player) => OnPlayerSpawn?.Invoke(player);
    public TestMenu? Menu;
    public int Reads;
    public bool Disabled;
    public bool GlobalEnabled = true;
    public void Remove(CCSPlayerController player) => PlayerRemoved?.Invoke(player, player.Group);
    public void LoadPlayer(CCSPlayerController player) => PlayerLoaded?.Invoke(player, player.Group);
    public FeatureState State = FeatureState.Enabled;
    public string Premium = """{"ScoreboardTag":"P","ChatTag":"[P]","ColorTag":"green","NameColor":"green","MessageColor":"grey"}""";
    public string TagPalette = """["teamcolor","red","teamcolor"]""";
    public void RegisterFeature(VipFeatureBase feature, FeatureType type) => Features.Add(feature.Feature, feature);
    public void UnRegisterFeature(VipFeatureBase feature) => Features.Remove(feature.Feature);
    public bool IsClientVip(CCSPlayerController player) => GlobalEnabled && player.Group != "GUEST";
    public bool PlayerHasFeature(CCSPlayerController player, string feature) =>
        !Disabled && player.Group != "GUEST" && (feature == "Tag" || player.Group == "PREMIUM");
    public FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature) => State;
    public string GetClientVipGroup(CCSPlayerController player) => player.Group;
    public T GetFeatureValue<T>(CCSPlayerController player, string feature)
    {
        Reads++;
        var json = feature switch
        {
            "Tag" when player.Group == "PREMIUM" => Premium,
            "Tag" => """{"ScoreboardTag":"V","ChatTag":"[V]","ColorTag":"blue","NameColor":"blue","MessageColor":"blue"}""",
            "TagColor" => TagPalette,
            _ => """["blue","red"]"""
        };
        return JsonSerializer.Deserialize<T>(json)!;
    }
    public T GetPlayerCookie<T>(ulong steamId, string key) => (T)Cookies.GetValueOrDefault((steamId, key))!;
    public void SetPlayerCookie<T>(ulong steamId, string key, T value) => Cookies[(steamId, key)] = value;
    public TestMenu CreateMenu(string title) => Menu = new TestMenu();
}

public sealed class ReloadableCore : Core
{
    public event Action? ConfigReloaded;
    public event Action? FeatureAvailabilityChanged;
    public int ConfigSubscribers => (ConfigReloaded?.GetInvocationList().Length ?? 0)
        + (FeatureAvailabilityChanged?.GetInvocationList().Length ?? 0);
    public void NotifyAvailability() => FeatureAvailabilityChanged?.Invoke();
    public void Reload() => ConfigReloaded?.Invoke();
}

public sealed class SimpleAdmin : ICS2_SimpleAdminApi
{
    public bool OnlineTime;
    public bool Ready = true;
    public bool LastAllowed;
    public Dictionary<PenaltyType, List<(DateTime EndDateTime, int Duration, bool Passed)>> Status = new();
    public Dictionary<PenaltyType, List<(DateTime EndDateTime, int Duration, bool Passed)>>
        GetPlayerMuteStatus(CCSPlayerController player) => Status;
}

public class LegacyAdminProxy : DispatchProxy
{
    public bool Throws;
    public readonly Dictionary<PenaltyType, List<(DateTime EndDateTime, int Duration, bool Passed)>> Status = new();
    protected override object Invoke(MethodInfo? method, object?[]? args) =>
        Throws ? throw new InvalidOperationException("Provider unavailable") : Status;
}
