using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Menu;
using Microsoft.Extensions.Logging;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace CounterStrikeSharp.API
{
    public static class Server
    {
        public static readonly Queue<Action> Pending = new();
        public static int Commands;
        public static void NextWorldUpdate(Action callback) => Pending.Enqueue(callback);
        public static void ExecuteCommand(string command) => Commands++;
        public static void Update()
        {
            for (int count = Pending.Count; count > 0; count--) Pending.Dequeue()();
        }
    }

    public static class Utilities
    {
        public static CCSPlayerController[] Players = [];
        public static int Enumerations;
        public static List<CCSPlayerController> GetPlayers()
        {
            Enumerations++;
            return [.. Players];
        }
    }
}

namespace CounterStrikeSharp.API.Core
{
    public enum HookResult { Continue, Stop }
    public enum HookMode { Pre, Post }
    public sealed class GameEventInfo { public bool DontBroadcast { get; set; } }

    public class BasePlugin
    {
        public virtual string ModuleName => "";
        public virtual string ModuleAuthor => "";
        public virtual string ModuleVersion => "";
        public virtual void Load(bool hotReload) { }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }
        public object Logger { get; } = new();

        public Delegate? Hook { get; private set; }
        public Func<CCSPlayerController?, CommandInfo, HookResult>? Reload { get; private set; }
        public bool FailHook { get; set; }
        public void RegisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler, HookMode mode)
        {
            if (mode != HookMode.Pre || Hook != null) throw new InvalidOperationException("Unexpected death hook");
            Hook = handler;
            if (FailHook) throw new InvalidOperationException("Hook registration failed");
        }
        public void DeregisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler, HookMode mode)
        {
            if (mode == HookMode.Pre && Equals(Hook, handler)) Hook = null;
        }
        public void AddCommandListener(string command, Func<CCSPlayerController?, CommandInfo, HookResult> handler, HookMode mode)
        {
            if (mode != HookMode.Pre || command != "css_vip_reload" || Reload != null)
                throw new InvalidOperationException("Unexpected reload hook");
            Reload = handler;
        }
        public void RemoveCommandListener(string command, Func<CCSPlayerController?, CommandInfo, HookResult> handler, HookMode mode)
        {
            if (mode == HookMode.Pre && command == "css_vip_reload" && Equals(Reload, handler)) Reload = null;
        }
    }

    public sealed class EventPlayerDeath(CCSPlayerController? attacker, CCSPlayerController? victim)
    {
        public string WeaponValue = "glock";
        public int AttackerReads, VictimReads, WeaponReads, WeaponWrites;
        public bool Headshot { get; set; } = true;
        public string WeaponItemid { get; set; } = "item";
        public int DmgHealth { get; set; } = 100;
        public CCSPlayerController? Assister { get; set; }
        public CCSPlayerController? Attacker { get { AttackerReads++; return attacker; } }
        public CCSPlayerController? Userid { get { VictimReads++; return victim; } }
        public string Weapon
        {
            get { WeaponReads++; return WeaponValue; }
            set { WeaponWrites++; WeaponValue = value; }
        }
    }

    public sealed class CCSPlayerController(int slot, ulong id = 1)
    {
        public bool IsValid { get; set; } = true;
        public bool IsBot { get; set; }
        public bool Vip { get; set; } = true;
        public bool HasFeature { get; set; } = true;
        public bool Alive { get; set; } = true;
        public int Team { get; set; } = 2;
        public string Group { get; set; } = "VIP";
        public FeatureState State { get; set; }
        public int SlotReads, SteamReads;
        public int Slot { get { SlotReads++; return slot; } }
        public ulong SteamID { get { SteamReads++; return id; } }
    }
}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public class PluginCapability<T>(string name) where T : class
    {
        public static Func<T?>? Provider { get; set; }
        public T? Get() => (Provider ?? throw new KeyNotFoundException(name))();
    }
}

namespace CounterStrikeSharp.API.Modules.Commands { public sealed class CommandInfo; }

namespace CounterStrikeSharp.API.Modules.Menu
{
    public interface IMenu
    {
        void AddMenuOption(string text, Action<CCSPlayerController, object?> action);
        void Open(CCSPlayerController player);
    }

    public sealed class TestMenu(string title) : IMenu
    {
        public string Title { get; } = title;
        public readonly List<(string Text, Action<CCSPlayerController, object?> Click)> Options = [];
        public bool Opened;
        public void AddMenuOption(string text, Action<CCSPlayerController, object?> action) => Options.Add((text, action));
        public void Open(CCSPlayerController player) => Opened = true;
        public void Click(int index, CCSPlayerController player) => Options[index].Click(player, null);
    }
}

namespace Microsoft.Extensions.Logging
{
    public static class Logging { public static void LogInformation(this object logger, string message) { } }
}

internal class TestApi : IVipCoreApi
{
    internal const string Cookie = "4ill_kill_icon";
    private static readonly JsonSerializerOptions Options = new() { ReadCommentHandling = JsonCommentHandling.Skip, WriteIndented = true };
    public event Action<CCSPlayerController>? OnPlayerSpawn;
    public event Action<CCSPlayerController, string>? PlayerLoaded, PlayerRemoved;
    public event Action? OnCoreReady;
    event Func<CCSPlayerController, string, FeatureState, FeatureType, HookResult?>? IVipCoreApi.OnPlayerUseFeature
    { add => throw new NotSupportedException(); remove => throw new NotSupportedException(); }

    public readonly Dictionary<ulong, object> Cookies = [];
    public readonly Dictionary<string, JsonElement> Groups = new(StringComparer.Ordinal);
    public VipFeatureBase? Active;
    public FeatureType Type;
    public bool Enabled = true, Available = true;
    public int ApiCalls, CatalogReads, GroupReads, CookieReads, CookieWrites, Registrations;
    public bool FailCatalogOnce;
    public string? Chat;
    public TestMenu? Menu;
    public int PlayerSubscribers => (OnPlayerSpawn?.GetInvocationList().Length ?? 0)
        + (PlayerLoaded?.GetInvocationList().Length ?? 0) + (PlayerRemoved?.GetInvocationList().Length ?? 0);
    public int ReadySubscribers => OnCoreReady?.GetInvocationList().Length ?? 0;
    public void Ready() => OnCoreReady?.Invoke();
    public void SetGroup(string group, string json) => Groups[group] = JsonSerializer.Deserialize<JsonElement>(json);
    public IEnumerable<(string feature, object value)> GetAllRegisteredFeatures()
    {
        if (Active != null) yield return (Active.Feature, "");
    }
    public void RegisterFeature(VipFeatureBase feature, FeatureType type)
    {
        if (Active != null) return;
        Active = feature;
        Type = type;
        Registrations++;
    }
    public void UnRegisterFeature(VipFeatureBase feature) { if (Active == feature) Active = null; }
    public bool IsClientVip(CCSPlayerController player) { ApiCalls++; return Enabled && player.Vip; }
    public bool PlayerHasFeature(CCSPlayerController player, string feature)
    { ApiCalls++; return Available && player.HasFeature && Groups.ContainsKey(player.Group); }
    public FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature)
    { ApiCalls++; return player.State; }
    public string GetClientVipGroup(CCSPlayerController player) { ApiCalls++; GroupReads++; return player.Group; }
    public T GetFeatureValue<T>(CCSPlayerController player, string feature)
    {
        ApiCalls++;
        CatalogReads++;
        if (FailCatalogOnce)
        {
            FailCatalogOnce = false;
            throw new JsonException();
        }
        return Groups[player.Group].Deserialize<T>(Options)!;
    }
    public T GetPlayerCookie<T>(ulong id, string key)
    {
        if (key != Cookie) throw new InvalidOperationException("Unexpected cookie key");
        ApiCalls++;
        CookieReads++;
        return Cookies.GetValueOrDefault(id) switch
        {
            T typed => typed,
            JsonElement json => json.Deserialize<T>(Options)!,
            _ => default!
        };
    }
    public void SetPlayerCookie<T>(ulong id, string key, T value)
    {
        if (key != Cookie) throw new InvalidOperationException("Unexpected cookie key");
        CookieWrites++;
        Cookies[id] = value!;
    }
    public IMenu CreateMenu(string title) => Menu = new TestMenu(title);
    public void PrintToChat(CCSPlayerController player, string message) => Chat = message;
    public void SetPlayerFeatureState(CCSPlayerController player, string feature, FeatureState state) => player.State = state;
    public void DisableAllFeatures() => Available = false;
    public void EnableAllFeatures() => Available = true;
    public string CoreConfigDirectory => throw new NotSupportedException();
    public string ModulesConfigDirectory => throw new NotSupportedException();
    public string GetDatabaseConnectionString => throw new NotSupportedException();
    public string[] GetVipGroups() => throw new NotSupportedException();
    public void UpdateClientVip(CCSPlayerController player, string name, string group, int time) => throw new NotSupportedException();
    public void SetClientVip(CCSPlayerController player, string group, int time) => throw new NotSupportedException();
    public void GiveClientVip(CCSPlayerController player, string group, int time) => throw new NotSupportedException();
    public void GiveClientTemporaryVip(CCSPlayerController player, string group, int time) => throw new NotSupportedException();
    public void RemoveClientVip(CCSPlayerController player) => throw new NotSupportedException();
    public void PrintToChatAll(string message) => throw new NotSupportedException();
    public string GetTranslatedText(string name, params object[] args) => throw new NotSupportedException();
    public bool IsPistolRound() => throw new NotSupportedException();
    public T LoadConfig<T>(string name, string path) => throw new NotSupportedException();
    public T LoadConfig<T>(string name) => throw new NotSupportedException();
    public int GetServerId() => throw new NotSupportedException();
}

internal sealed class ReloadApi : TestApi, IVipConfigReloadApi
{
    public event Action? ConfigReloaded;
    public int ReloadSubscribers => ConfigReloaded?.GetInvocationList().Length ?? 0;
    public void NotifyReload() => ConfigReloaded?.Invoke();
}
