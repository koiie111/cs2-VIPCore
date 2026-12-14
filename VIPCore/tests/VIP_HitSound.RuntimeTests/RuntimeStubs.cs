using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Menu;
using static VipCoreApi.IVipCoreApi;

namespace CounterStrikeSharp.API
{
    public static class Server
    {
        public static int MaxPlayers => 64;
        internal static readonly Queue<Action> Pending = new();
        public static void NextWorldUpdate(Action callback) => Pending.Enqueue(callback);
        public static void NextFrame(Action callback) => Pending.Enqueue(callback);
        internal static void Advance()
        {
            var count = Pending.Count;
            for (var i = 0; i < count; i++) Pending.Dequeue()();
        }
    }
    public static class Utilities
    {
        internal static readonly Dictionary<int, CCSPlayerController> Players = new();
        internal static int PlayerScans, SlotLookups;
        public static List<CCSPlayerController> GetPlayers()
        {
            PlayerScans++;
            var result = new List<CCSPlayerController>();
            for (var slot = 0; slot < Server.MaxPlayers; slot++)
            {
                var player = GetPlayerFromSlot(slot);
                if (player is { IsValid: true, Connected: PlayerConnectedState.Connected }) result.Add(player);
            }
            return result;
        }
        public static CCSPlayerController? GetPlayerFromSlot(int slot) { SlotLookups++; return Players.GetValueOrDefault(slot); }
    }
}
namespace CounterStrikeSharp.API.Core.Capabilities
{
    public sealed class PluginCapability<T>(string name) where T : class
    {
        internal static T? Value;
        public T? Get() => name == "vipcore:core" ? Value : null;
    }
}
namespace CounterStrikeSharp.API.Modules.Cvars
{
    public sealed class ConVar
    {
        internal static readonly ConVar Ffa = new();
        internal bool Enabled;
        public static ConVar? Find(string name) => name == "mp_teammates_are_enemies" ? Ffa : null;
        public T GetPrimitiveValue<T>() => (T)(object)Enabled;
    }
}
namespace CounterStrikeSharp.API.Modules.Utils
{
    public enum HitGroup_t { HITGROUP_GENERIC, HITGROUP_HEAD }
    public sealed class RecipientFilter
    {
        internal readonly List<CCSPlayerController> Players = new();
        public void Add(CCSPlayerController player) => Players.Add(player);
    }
    public sealed class CHandle<T>(T? value) where T : class
    {
        public T? Value { get; set; } = value;
        public uint Raw => Value is CEntityInstance entity ? entity.Index : 0;
        public uint Index => Raw;
    }
}
namespace CounterStrikeSharp.API.Modules.Commands
{
    public sealed class CommandInfo;
}
namespace CounterStrikeSharp.API.Core
{
    using CounterStrikeSharp.API.Modules.Commands;
    using CounterStrikeSharp.API.Modules.Utils;
    public enum HookResult { Continue, Handled, Stop }
    public enum HookMode { Pre, Post }
    public enum PlayerConnectedState { Connected, Disconnected }
    public sealed class GameEventInfo;
    public class CEntityInstance
    {
        public bool IsValid { get; set; } = true;
        public uint Index { get; set; }
    }
    public class CBasePlayerPawn : CEntityInstance
    {
        public ObserverServices? ObserverServices { get; set; }
    }
    public sealed class CCSPlayerPawn : CBasePlayerPawn;
    public sealed class ObserverServices
    {
        public CHandle<CBasePlayerPawn> ObserverTarget { get; set; } = new(null);
    }
    public sealed record SoundCall(string Name, float Volume, int[] Slots);
    public sealed class CCSPlayerController : CEntityInstance
    {
        public int Slot { get; set; }
        public ulong SteamID { get; set; }
        public uint UserId { get; set; }
        public bool IsBot { get; set; }
        public bool IsHLTV { get; set; }
        public PlayerConnectedState Connected { get; set; } = PlayerConnectedState.Connected;
        public int Team { get; set; } = 2;
        public int TeamNum { get => Team; set => Team = value; }
        public bool PawnIsAlive { get; set; } = true;
        public CHandle<CCSPlayerPawn> PlayerPawn { get; set; } = new(null);
        public CHandle<CBasePlayerPawn> Pawn { get; set; } = new(null);
        internal static bool RecordOutput = true;
        internal static long CommandCount, SoundCount, RecipientCount;
        internal readonly List<string> Commands = new();
        internal readonly List<SoundCall> Sounds = new();
        public void ExecuteClientCommand(string command)
        {
            CommandCount++; RecipientCount++;
            if (RecordOutput) Commands.Add(command);
        }
        public void EmitSound(string name, RecipientFilter? filter = null, float volume = 1f)
        {
            SoundCount++; RecipientCount += filter?.Players.Count ?? 1;
            if (RecordOutput) Sounds.Add(new(name, volume, filter?.Players.Select(p => p.Slot).ToArray() ?? [Slot]));
        }
    }
    public sealed class EventPlayerHurt
    {
        public CCSPlayerController? Attacker { get; set; }
        public CCSPlayerController? Userid { get; set; }
        public int Hitgroup { get; set; }
    }
    public static class Listeners
    {
        public delegate void OnMapStart(string map);
        public delegate void OnMapEnd();
        public delegate void OnClientDisconnect(int slot);
        public delegate void OnClientDisconnectPost(int slot);
        public delegate void OnClientPutInServer(int slot);
    }
    public abstract class BasePlugin
    {
        internal readonly Dictionary<Type, Delegate> Events = new();
        internal readonly Dictionary<Type, Delegate> ListenersMap = new();
        internal readonly Dictionary<(string, HookMode), Delegate> Commands = new();
        public abstract string ModuleAuthor { get; }
        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }
        public abstract string ModuleDescription { get; }
        public virtual void Load(bool hotReload) { }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }
        public void RegisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler, HookMode mode = HookMode.Post) => Events[typeof(T)] = handler;
        public void DeregisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler, HookMode mode = HookMode.Post) => Events.Remove(typeof(T));
        public void RegisterListener<T>(T handler) where T : Delegate => ListenersMap[typeof(T)] = Delegate.Combine(ListenersMap.GetValueOrDefault(typeof(T)), handler);
        public void RemoveListener<T>(T handler) where T : Delegate
        {
            var rest = Delegate.Remove(ListenersMap.GetValueOrDefault(typeof(T)), handler);
            if (rest == null) ListenersMap.Remove(typeof(T)); else ListenersMap[typeof(T)] = rest;
        }
        public void AddCommandListener(string name, Func<CCSPlayerController?, CommandInfo, HookResult> handler, HookMode mode = HookMode.Pre) => Commands.Add((name, mode), handler);
        public void RemoveCommandListener(string name, Func<CCSPlayerController?, CommandInfo, HookResult> handler, HookMode mode = HookMode.Pre) => Commands.Remove((name, mode));
        internal void Fire<T>(T ev) { if (Events.TryGetValue(typeof(T), out var d)) ((Func<T, GameEventInfo, HookResult>)d)(ev, new()); }
        internal void Invoke<T>(Action<T> invoke) where T : Delegate
        {
            if (ListenersMap.TryGetValue(typeof(T), out var d)) foreach (var callback in d.GetInvocationList()) invoke((T)callback);
        }
        internal void Command(string name, HookMode mode = HookMode.Pre)
        {
            if (Commands.TryGetValue((name, mode), out var d)) ((Func<CCSPlayerController?, CommandInfo, HookResult>)d)(null, new());
        }
    }
}
namespace CounterStrikeSharp.API.Modules.Menu
{
    public sealed class ChatMenuOption(string text, Action<CCSPlayerController, ChatMenuOption> callback, bool disabled)
    {
        public string Text { get; } = text;
        public bool Disabled { get; } = disabled;
        internal readonly Action<CCSPlayerController, ChatMenuOption> Callback = callback;
    }
    public interface IMenu
    {
        void AddMenuOption(string text, Action<CCSPlayerController, ChatMenuOption> callback, bool disabled = false);
        void Open(CCSPlayerController player);
    }
    public sealed class TestMenu(VipCoreApi.FakeApi api, string title) : IMenu
    {
        internal string Title => title;
        internal readonly List<ChatMenuOption> Options = new();
        public void AddMenuOption(string text, Action<CCSPlayerController, ChatMenuOption> callback, bool disabled = false) => Options.Add(new(text, callback, disabled));
        public void Open(CCSPlayerController player) => api.Menu = this;
        internal void Click(CCSPlayerController player, string prefix)
        {
            var item = Options.Single(o => o.Text.StartsWith(prefix, StringComparison.Ordinal));
            if (item.Disabled) throw new InvalidOperationException($"Menu option {prefix} is disabled");
            item.Callback(player, item);
        }
    }
}
namespace VipCoreApi
{
    public interface IVipCoreApi
    {
        enum FeatureType { Toggle, Selectable, Hide }
        enum FeatureState { Enabled, Disabled, NoAccess }
        event Action? OnCoreReady;
        event Action<CCSPlayerController>? OnPlayerSpawn;
        event Action<CCSPlayerController, string>? PlayerLoaded;
        event Action<CCSPlayerController, string>? PlayerRemoved;
        void RegisterFeature(VipFeatureBase feature, FeatureType type);
        void UnRegisterFeature(VipFeatureBase feature);
        string GetClientVipGroup(CCSPlayerController player);
        IEnumerable<(string feature, object value)> GetAllRegisteredFeatures();
    }
    public abstract class VipFeatureBase
    {
        public IVipCoreApi Api { get; set; }
        private FakeApi Core => (FakeApi)Api;
        public abstract string Feature { get; }
        protected VipFeatureBase(IVipCoreApi api)
        {
            Api = api;
            api.OnPlayerSpawn += OnPlayerSpawn;
            api.PlayerLoaded += OnPlayerLoaded;
            api.PlayerRemoved += OnPlayerRemoved;
        }
        public virtual void OnPlayerSpawn(CCSPlayerController player) { }
        public virtual void OnPlayerLoaded(CCSPlayerController player, string group) { }
        public virtual void OnPlayerRemoved(CCSPlayerController player, string group) { }
        public virtual void OnSelectItem(CCSPlayerController player, FeatureState state) { }
        public string GetClientVipGroup(CCSPlayerController player) => Core.GetClientVipGroup(player);
        public bool IsClientVip(CCSPlayerController player) { Core.VipChecks++; return Core.Groups.ContainsKey(player.SteamID); }
        public bool PlayerHasFeature(CCSPlayerController player) { Core.AccessChecks++; return Core.Available && Core.Entries.ContainsKey(Core.GetClientVipGroup(player)); }
        public FeatureState GetPlayerFeatureState(CCSPlayerController player) { Core.StateChecks++; return Core.States.GetValueOrDefault(player.SteamID, FeatureState.Enabled); }
        public T GetFeatureValue<T>(CCSPlayerController player)
        {
            Core.Deserializations++;
            return JsonSerializer.Deserialize<T>(Core.Entries[Core.GetClientVipGroup(player)])!;
        }
        public T GetPlayerCookie<T>(ulong id, string key)
        {
            Core.CookieReads++;
            return Core.Cookies.TryGetValue((id, key), out var value) ? (T)value : default!;
        }
        public void SetPlayerCookie<T>(ulong id, string key, T value) => Core.Cookies[(id, key)] = value!;
        public string GetTranslatedText(string key, params object[] args) => key + (args.Length == 0 ? "" : ":" + string.Join(",", args));
        public IMenu CreateMenu(string title) => new TestMenu(Core, title);
        public void PrintToChat(CCSPlayerController player, string text) { }
    }
    public class FakeApi : IVipCoreApi
    {
        public event Action? OnCoreReady;
        public event Action<CCSPlayerController>? OnPlayerSpawn;
        public event Action<CCSPlayerController, string>? PlayerLoaded;
        public event Action<CCSPlayerController, string>? PlayerRemoved;
        internal readonly Dictionary<ulong, string> Groups = new();
        internal readonly Dictionary<string, string> Entries = new();
        internal readonly Dictionary<ulong, FeatureState> States = new();
        internal readonly Dictionary<(ulong, string), object> Cookies = new();
        internal int Deserializations, CookieReads, VipChecks, AccessChecks, StateChecks, GroupReads, Registrations, Unregistrations;
        internal bool Available = true;
        internal VipFeatureBase? Feature;
        internal TestMenu? Menu;
        public string GetClientVipGroup(CCSPlayerController player) { GroupReads++; return Groups.GetValueOrDefault(player.SteamID, ""); }
        public IEnumerable<(string feature, object value)> GetAllRegisteredFeatures() => Feature == null ? [] : [(Feature.Feature, "")];
        public void RegisterFeature(VipFeatureBase feature, FeatureType type) { Registrations++; Feature = feature; }
        public void UnRegisterFeature(VipFeatureBase feature) { Unregistrations++; Feature = null; }
        internal void Ready() => OnCoreReady?.Invoke();
        internal void LoadPlayer(CCSPlayerController player, string group) { Groups[player.SteamID] = group; PlayerLoaded?.Invoke(player, group); }
        internal void RemovePlayer(CCSPlayerController player) { var group = GetClientVipGroup(player); Groups.Remove(player.SteamID); PlayerRemoved?.Invoke(player, group); }
        internal virtual int SubscriberCount => (OnCoreReady?.GetInvocationList().Length ?? 0) + (OnPlayerSpawn?.GetInvocationList().Length ?? 0) + (PlayerLoaded?.GetInvocationList().Length ?? 0) + (PlayerRemoved?.GetInvocationList().Length ?? 0);
    }
    public sealed class NotifyingApi : FakeApi
    {
        public event Action? ConfigReloaded;
        internal void Reload() => ConfigReloaded?.Invoke();
        internal override int SubscriberCount => base.SubscriberCount + (ConfigReloaded?.GetInvocationList().Length ?? 0);
    }
}
