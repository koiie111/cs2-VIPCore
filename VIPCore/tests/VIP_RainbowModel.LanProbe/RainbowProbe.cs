using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

public class RainbowProbe : BasePlugin
{
    public override string ModuleName => "RainbowModel regression probe";
    public override string ModuleVersion => "1";
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Key = "RainbowModel";

    private static IVipCoreApi Api => new PluginCapability<IVipCoreApi>("vipcore:core").Get()!;
    private static object Core => Api.GetType().GetField("_vipCore", Fields)!.GetValue(Api)!;
    private static CCSPlayerController[] Bots => Utilities.GetPlayers().Where(p => p.IsBot && p.PawnIsAlive).ToArray();

    private static Delegate[] Subscribers(string name) =>
        (((Delegate?)Api.GetType().GetField(name, Fields)!.GetValue(Api))?.GetInvocationList() ?? [])
        .Where(d => d.Target?.GetType().FullName == "VIP_RainbowModel.RainbowModel").ToArray();

    private static Action<CCSPlayerController> Spawn => (Action<CCSPlayerController>)Subscribers("OnPlayerSpawn").Single();

    private static void Select(CCSPlayerController player, FeatureState state)
    {
        var feature = Spawn.Target!;
        feature.GetType().GetMethod("OnSelectItem")!.Invoke(feature, [player, state]);
    }

    private static Dictionary<string, FeatureState> Seed(CCSPlayerController player, bool enabled)
    {
        var core = Core;
        var users = (IDictionary)core.GetType().GetField("Users")!.GetValue(core)!;
        var id = player.AuthorizedSteamID?.SteamId64 ?? player.SteamID;
        var user = users[id] ?? Activator.CreateInstance(core.GetType().Assembly.GetType("VIPCore.User")!)!;
        user.GetType().GetProperty("group")!.SetValue(user, "QA");
        users[id] = user;
        ((bool[])core.GetType().GetField("IsClientVip")!.GetValue(core)!)[player.Slot] = true;
        var states = (Dictionary<string, FeatureState>)user.GetType().GetProperty("FeatureState")!.GetValue(user)!;
        states[Key] = FeatureState.Enabled;
        var config = core.GetType().GetProperty("Config")!.GetValue(core)!;
        var group = ((IDictionary)config.GetType().GetProperty("Groups")!.GetValue(config)!)["QA"]!;
        ((IDictionary)group.GetType().GetProperty("Values")!.GetValue(group)!)[Key] = JsonSerializer.SerializeToElement(enabled);
        // This probe edits the test configuration in memory. Publish the same reload signal as VIPCore.
        Api.GetType().GetMethod("NotifyConfigReloaded", Fields)!.Invoke(Api, null);
        return states;
    }

    private static Action[] Callbacks()
    {
        var field = typeof(FunctionReference).GetField("TargetMethodToFunctionReferencesMap", BindingFlags.Static | BindingFlags.NonPublic)!;
        return ((IDictionary)field.GetValue(null)!).Keys.OfType<Action>()
            .Where(d => d.Target?.GetType().FullName?.StartsWith("VIP_RainbowModel.RainbowModel+", StringComparison.Ordinal) == true)
            .ToArray();
    }

    private static BasePlugin Module
    {
        get
        {
            var owner = Spawn.Target!;
            var pluginField = owner.GetType().GetFields(Fields).Single(f => f.FieldType == typeof(BasePlugin));
            return (BasePlugin)pluginField.GetValue(owner)!;
        }
    }

    public override void Load(bool hotReload)
    {
        AddCommand("css_rainbow_status", "", (_, c) => c.ReplyToCommand(
            $"STATUS bots={Bots.Length} spawn={Subscribers("OnPlayerSpawn").Length} loaded={Subscribers("PlayerLoaded").Length} removed={Subscribers("PlayerRemoved").Length} refs={Callbacks().Length}"));
        AddCommand("css_rainbow_after_unload", "", (_, c) =>
        {
            var p = Bots[0];
            Seed(p, true);
            foreach (var callback in Subscribers("OnPlayerSpawn").Cast<Action<CCSPlayerController>>()) callback(p);
            c.ReplyToCommand($"AFTER refs={Callbacks().Length}");
        });
        AddCommand("css_rainbow_color", "", (_, c) =>
        {
            var p = Bots[0];
            c.ReplyToCommand($"COLOR {p.PlayerPawn.Value!.Render.ToArgb():X8} refs={Callbacks().Length} timers={Module.Timers.Count}");
        });
        AddCommand("css_rainbow_start", "", (_, c) =>
        {
            var p = Bots[0];
            Seed(p, true);
            p.PlayerPawn.Value!.Render = System.Drawing.Color.White;
            var flags = p.Flags;
            try
            {
                p.Flags &= ~(uint)CounterStrikeSharp.API.Modules.Utils.PlayerFlags.FL_FAKECLIENT;
                new EventPlayerSpawn(true) { Userid = p }.FireEvent(true);
            }
            finally { p.Flags = flags; }
            c.ReplyToCommand("QUEUED");
        });
        AddCommand("css_rainbow_action", "", (_, c) =>
        {
            var p = Bots[0];
            switch (c.GetArg(1))
            {
                case "off": Select(p, FeatureState.Disabled); break;
                case "false": Seed(p, false); break;
                case "disabled": Seed(p, true)[Key] = FeatureState.Disabled; break;
                case "noaccess": Seed(p, true)[Key] = FeatureState.NoAccess; break;
                case "block": Api.DisableAllFeatures(); break;
                case "unblock": Api.EnableAllFeatures(); break;
                case "death": new EventPlayerDeath(true) { Userid = p }.FireEvent(true); break;
                case "toggle": Seed(p, true); Select(p, FeatureState.Enabled); break;
                case "removed":
                    foreach (var callback in Subscribers("PlayerRemoved").Cast<Action<CCSPlayerController, string>>()) callback(p, "QA");
                    break;
            }
            c.ReplyToCommand("ACTION");
        });
        AddCommand("css_rainbow_cycles", "", (_, c) =>
        {
            var p = Bots[0];
            Seed(p, true);
            for (var i = 0; i < 100; i++)
            {
                Spawn(p);
                Select(p, FeatureState.Disabled);
            }
            c.ReplyToCommand($"CYCLES refs={Callbacks().Length} timers={Module.Timers.Count}");
        });
        AddCommand("css_rainbow_stale", "", (_, c) =>
        {
            var p = Bots[0];
            Seed(p, true);
            Spawn(p);
            var old = Callbacks().Single();
            Spawn(p);
            var pawn = p.PlayerPawn.Value!;
            pawn.Render = System.Drawing.Color.White;
            old();
            c.ReplyToCommand($"STALE {pawn.Render.ToArgb():X8} refs={Callbacks().Length} timers={Module.Timers.Count}");
            Select(p, FeatureState.Disabled);
        });
        AddCommand("css_rainbow_bench", "", (_, c) =>
        {
            var players = Bots.Take(6).ToArray();
            var dispatch = Spawn;
            var mode = c.GetArg(1);
            var player = players[0];
            var module = Module;
            var startRefs = Callbacks().ToHashSet();
            foreach (var p in players) Seed(p, mode != "deny");
            if (mode == "single") dispatch(player);
            if (mode == "batch") foreach (var p in players) dispatch(p);
            var callbacks = Callbacks().Where(d => !startRefs.Contains(d)).ToArray();
            if (mode is "single" or "batch" && callbacks.Length != (mode == "single" ? 1 : players.Length))
                throw new InvalidOperationException("Unexpected active callback count");
            Action sample = mode switch
            {
                "deny" => () => dispatch(player),
                "single" or "batch" => () => { foreach (var callback in callbacks) callback(); },
                "cycle" => () => { dispatch(player); Select(player, FeatureState.Disabled); },
                "death" => () => new EventPlayerDeath(true) { Userid = player }.FireEvent(true),
                _ => throw new ArgumentException(mode)
            };
            var results = new double[128];
            for (var i = -16; i < results.Length; i++)
            {
                var begin = Stopwatch.GetTimestamp();
                sample();
                var elapsed = Stopwatch.GetElapsedTime(begin).TotalMicroseconds;
                if (i >= 0) results[i] = elapsed;
            }
            foreach (var p in players) Select(p, FeatureState.Disabled);
            Array.Sort(results);
            c.ReplyToCommand(FormattableString.Invariant(
                $"BENCH {mode} n={results.Length} active={callbacks.Length} median={results[64]:F3} p95={results[121]:F3} sum={results.Sum():F3} refs={Callbacks().Length} timers={module.Timers.Count}"));
        });
    }
}
