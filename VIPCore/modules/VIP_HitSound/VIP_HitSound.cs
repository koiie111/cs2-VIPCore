using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_HitSound;

public class VipHitSound : BasePlugin
{
    public override string ModuleAuthor => "ByDexterTR (original), ported for cs2-VIPCore";
    public override string ModuleName => "[VIP] Hit Sound";
    public override string ModuleVersion => "1.0.1";
    public override string ModuleDescription => "Plays a selectable sound when a VIP player hits an enemy";

    private HitSound? _hitSound;
    private IVipCoreApi? _api;
    private bool _unloaded;
    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void Load(bool hotReload) => Server.NextWorldUpdate(Initialize);
    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_unloaded) return;
        if (_api == null)
        {
            try { _api = PluginCapability.Get(); }
            catch (KeyNotFoundException) { return; }
            if (_api == null) return;
            _api.OnCoreReady += RegisterFeature;
        }
        RegisterFeature();
    }

    private void RegisterFeature()
    {
        if (_unloaded || _api == null || _hitSound != null ||
            _api.GetAllRegisteredFeatures().Any(f => f.feature == "HitSound")) return;
        var feature = new HitSound(this, _api);
        try
        {
            _api.RegisterFeature(feature, FeatureType.Selectable);
            _hitSound = feature;
        }
        catch
        {
            feature.Stop();
            _api.UnRegisterFeature(feature);
            throw;
        }
    }

    public override void Unload(bool hotReload)
    {
        _unloaded = true;
        if (_api == null) return;
        _api.OnCoreReady -= RegisterFeature;
        if (_hitSound is { } feature)
        {
            _hitSound = null;
            try { feature.Stop(); }
            finally { _api.UnRegisterFeature(feature); }
        }
        _api = null;
    }
}

public class HitSoundEntry
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    /// <summary>Sound file played on the client with playvol.</summary>
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    /// <summary>Built-in soundevent; wins over path when both are set.</summary>
    [JsonPropertyName("emit")] public string Emit { get; set; } = "";
    [JsonPropertyName("volume")] public float Volume { get; set; } = 1f;
    [JsonPropertyName("hs")] public bool Hs { get; set; }
}

public class HitSound : VipFeatureBase
{
    private const string NormalCookie = "hitsound_normal";
    private const string HeadshotCookie = "hitsound_hs";
    private const string VolumeCookie = "hitsound_volume";
    private const string SpectatorsCookie = "hitsound_spectators";
    private const string Off = "off";
    private static readonly int[] VolumeSteps = { 10, 25, 50, 75, 100 };
    private ConVar? _cvFfa;

    private sealed class Prefs
    {
        public ulong Owner;
        public string? Normal;
        public string? Hs;
        public int Volume = 100;
        public bool Spectators = true;
    }

    private sealed class Catalog
    {
        private readonly List<HitSoundEntry> _entries;
        private List<HitSoundEntry>? _normalEntries;
        private List<HitSoundEntry>? _headshotEntries;
        private readonly Dictionary<string, HitSoundEntry>? _normal;
        private readonly Dictionary<string, HitSoundEntry>? _headshot;
        private readonly HitSoundEntry? _firstNormal;
        public List<HitSoundEntry> Normal => _normalEntries ??= _entries.Where(e => !e.Hs).ToList();
        public List<HitSoundEntry> Headshot => _headshotEntries ??= _entries.Where(e => e.Hs).ToList();

        public Catalog(List<HitSoundEntry> entries, bool indexed)
        {
            // This deserialized list belongs to the module; filter in place instead of copying it.
            entries.RemoveAll(e => e.Name.Length == 0 || (e.Path.Length == 0 && e.Emit.Length == 0));
            _entries = entries;
            if (indexed)
            {
                _normal = new(StringComparer.Ordinal);
                _headshot = new(StringComparer.Ordinal);
            }
            foreach (var entry in entries)
            {
                if (!entry.Hs) _firstNormal ??= entry;
                (entry.Hs ? _headshot : _normal)?.TryAdd(entry.Name, entry);
            }
        }

        public HitSoundEntry? Pick(string? setting, bool hs)
        {
            if (setting == Off) return null;
            if (setting == null) return hs ? null : _firstNormal;
            if ((hs ? _headshot : _normal) is { } index) return index.GetValueOrDefault(setting);
            // Old API: no cross-event cache, so do not build an index on every hit.
            foreach (var entry in _entries)
                if (entry.Hs == hs && entry.Name == setting) return entry;
            return null;
        }

        public bool SameAs(Catalog other) => Same(Normal, other.Normal) && Same(Headshot, other.Headshot);
        private static bool Same(List<HitSoundEntry> a, List<HitSoundEntry> b)
        {
            if (a.Count != b.Count) return false;
            for (var i = 0; i < a.Count; i++)
                if (a[i].Name != b[i].Name || a[i].Path != b[i].Path || a[i].Emit != b[i].Emit ||
                    !a[i].Volume.Equals(b[i].Volume)) return false;
            return true;
        }
    }

    private readonly VipHitSound _plugin;
    private readonly Dictionary<int, Prefs> _prefs = new();
    private readonly Dictionary<string, Catalog> _catalogs = new(StringComparer.Ordinal);
    private readonly EventInfo? _reloadEvent;
    private bool _reloadPending;
    private uint _catalogGeneration;
    private bool _stopped;
    public override string Feature => "HitSound";

    public HitSound(VipHitSound plugin, IVipCoreApi api) : base(api)
    {
        _plugin = plugin;
        // The checked-in reference DLL predates the optional reload interface.
        var reload = api.GetType().GetEvent("ConfigReloaded");
        if (reload?.EventHandlerType == typeof(Action))
        {
            _reloadEvent = reload;
            reload.AddEventHandler(api, (Action)InvalidateCatalogs);
        }
        plugin.AddCommandListener("css_vip_reload", BeforeReload, HookMode.Pre);
        plugin.RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt);
        plugin.RegisterListener<Listeners.OnClientDisconnectPost>(OnDisconnect);
        plugin.RegisterListener<Listeners.OnMapStart>(OnMapStart);
        plugin.RegisterListener<Listeners.OnMapEnd>(OnMapEnd);
    }

    private void InvalidateCatalogs()
    {
        _catalogGeneration++;
        _catalogs.Clear();
    }

    private HookResult BeforeReload(CCSPlayerController? player, CommandInfo info)
    {
        // Invalidate even a partial attempt: vip.json is installed before later config files load.
        // Do not infer command authorization here (CSS supports permission overrides).
        InvalidateCatalogs();
        if (!_reloadPending && !_stopped)
        {
            _reloadPending = true;
            Server.NextWorldUpdate(() =>
            {
                if (_stopped) return;
                InvalidateCatalogs();
                _reloadPending = false;
            });
        }
        return HookResult.Continue;
    }

    private void OnDisconnect(int slot) => _prefs.Remove(slot);
    private void OnMapStart(string _) => OnMapEnd();
    private void OnMapEnd()
    {
        _prefs.Clear();
        InvalidateCatalogs();
    }

    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        Api.OnPlayerSpawn -= OnPlayerSpawn;
        Api.PlayerLoaded -= OnPlayerLoaded;
        Api.PlayerRemoved -= OnPlayerRemoved;
        _reloadEvent?.RemoveEventHandler(Api, (Action)InvalidateCatalogs);
        _plugin.RemoveCommandListener("css_vip_reload", BeforeReload, HookMode.Pre);
        _plugin.DeregisterEventHandler<EventPlayerHurt>(OnPlayerHurt);
        _plugin.RemoveListener<Listeners.OnClientDisconnectPost>(OnDisconnect);
        _plugin.RemoveListener<Listeners.OnMapStart>(OnMapStart);
        _plugin.RemoveListener<Listeners.OnMapEnd>(OnMapEnd);
        OnMapEnd();
    }

    public override void OnPlayerLoaded(CCSPlayerController player, string group) => _prefs.Remove(player.Slot);
    public override void OnPlayerRemoved(CCSPlayerController player, string group) => _prefs.Remove(player.Slot);

    private bool HasAccess(CCSPlayerController player) =>
        IsClientVip(player) && PlayerHasFeature(player) && GetPlayerFeatureState(player) == FeatureState.Enabled;

    private bool CanUseMenu(CCSPlayerController player) => !_stopped &&
        player is { IsValid: true, IsBot: false } && HasAccess(player);

    private HookResult OnPlayerHurt(EventPlayerHurt ev, GameEventInfo info)
    {
        if (_stopped) return HookResult.Continue;
        var attacker = ev.Attacker;
        var victim = ev.Userid;
        if (attacker is not { IsValid: true, IsBot: false } || victim is not { IsValid: true } ||
            attacker.Slot == victim.Slot || !HasAccess(attacker)) return HookResult.Continue;
        if (victim.Team == attacker.Team)
        {
            _cvFfa ??= ConVar.Find("mp_teammates_are_enemies");
            if (!(_cvFfa?.GetPrimitiveValue<bool>() ?? false)) return HookResult.Continue;
        }
        var prefs = Load(attacker);
        var headshot = ev.Hitgroup == (int)HitGroup_t.HITGROUP_HEAD;
        if (prefs.Normal == Off && (!headshot || prefs.Hs == null || prefs.Hs == Off))
            return HookResult.Continue;
        var entries = TryGetEntries(attacker);
        if (entries == null) return HookResult.Continue;
        var entry = headshot ? entries.Pick(prefs.Hs, true) : null;
        entry ??= entries.Pick(prefs.Normal, false);
        if (entry != null) Play(attacker, entry, prefs.Volume, prefs.Spectators);
        return HookResult.Continue;
    }

    public override void OnSelectItem(CCSPlayerController player, FeatureState state)
    {
        if (!CanUseMenu(player)) return;
        var entries = TryGetEntries(player);
        if (entries == null) return;
        var prefs = Load(player);
        var group = GetClientVipGroup(player);
        var generation = _catalogGeneration;
        var menu = CreateMenu(GetTranslatedText(Feature));
        if (entries.Normal.Count > 0)
            menu.AddMenuOption(GetTranslatedText("hitsound.Normal"), (controller, _) =>
            {
                if (MenuCurrent(controller, prefs, group, generation, entries)) OpenCategory(controller, entries, false);
            });
        if (entries.Headshot.Count > 0)
            menu.AddMenuOption(GetTranslatedText("hitsound.Headshot"), (controller, _) =>
            {
                if (MenuCurrent(controller, prefs, group, generation, entries)) OpenCategory(controller, entries, true);
            });
        menu.AddMenuOption(GetTranslatedText("hitsound.Volume", prefs.Volume), (controller, _) =>
        {
            if (!MenuCurrent(controller, prefs, group, generation, entries)) return;
            var next = VolumeSteps.FirstOrDefault(v => v > prefs.Volume);
            prefs.Volume = next == 0 ? VolumeSteps[0] : next;
            SetPlayerCookie(controller.SteamID, VolumeCookie, prefs.Volume);
            var preview = entries.Pick(prefs.Normal, false) ?? entries.Pick(prefs.Hs, true);
            if (preview != null) Play(controller, preview, prefs.Volume, false);
            OnSelectItem(controller, state);
        });
        menu.AddMenuOption(GetTranslatedText("hitsound.Spectators",
            GetTranslatedText(prefs.Spectators ? "hitsound.Yes" : "hitsound.No")), (controller, _) =>
        {
            if (!MenuCurrent(controller, prefs, group, generation, entries)) return;
            prefs.Spectators = !prefs.Spectators;
            SetPlayerCookie(controller.SteamID, SpectatorsCookie, prefs.Spectators ? 1 : 2);
            OnSelectItem(controller, state);
        });
        menu.Open(player);
    }

    private bool MenuCurrent(CCSPlayerController player, Prefs prefs, string group, uint generation, Catalog entries)
    {
        if (!CanUseMenu(player) || player.SteamID != prefs.Owner ||
            !_prefs.TryGetValue(player.Slot, out var current) || !ReferenceEquals(current, prefs)) return false;
        var live = TryGetEntries(player);
        if (generation == _catalogGeneration && GetClientVipGroup(player) == group && live != null &&
            (ReferenceEquals(live, entries) || entries.SameAs(live))) return true;
        OnSelectItem(player, FeatureState.Enabled);
        return false;
    }

    private void OpenCategory(CCSPlayerController player, Catalog entries, bool hs)
    {
        var category = hs ? entries.Headshot : entries.Normal;
        var prefs = Load(player);
        var group = GetClientVipGroup(player);
        var generation = _catalogGeneration;
        var current = (hs ? prefs.Hs : prefs.Normal) ?? (hs ? Off : category.FirstOrDefault()?.Name ?? Off);
        var categoryName = GetTranslatedText(hs ? "hitsound.Headshot" : "hitsound.Normal");
        var menu = CreateMenu(categoryName);
        menu.AddMenuOption(GetTranslatedText("hitsound.Disable"), (controller, _) =>
        {
            if (!MenuCurrent(controller, prefs, group, generation, entries)) return;
            Save(controller, prefs, hs, Off);
            PrintToChat(controller, GetTranslatedText("hitsound.Off", categoryName));
        }, current == Off);
        foreach (var entry in category)
            menu.AddMenuOption(entry.Name, (controller, _) =>
            {
                if (!MenuCurrent(controller, prefs, group, generation, entries)) return;
                Save(controller, prefs, hs, entry.Name);
                PrintToChat(controller, GetTranslatedText("hitsound.On", entry.Name));
                Play(controller, entry, prefs.Volume, false);
            }, current == entry.Name);
        menu.Open(player);
    }

    private void Save(CCSPlayerController player, Prefs prefs, bool hs, string value)
    {
        if (hs) prefs.Hs = value;
        else prefs.Normal = value;
        SetPlayerCookie(player.SteamID, hs ? HeadshotCookie : NormalCookie, value);
    }

    private Prefs Load(CCSPlayerController player)
    {
        var owner = player.SteamID;
        if (_prefs.TryGetValue(player.Slot, out var cached) && cached.Owner == owner) return cached;
        var normal = GetPlayerCookie<string>(owner, NormalCookie);
        var hs = GetPlayerCookie<string>(owner, HeadshotCookie);
        var volume = GetPlayerCookie<int>(owner, VolumeCookie);
        var spectators = GetPlayerCookie<int>(owner, SpectatorsCookie);
        var loaded = new Prefs
        {
            Owner = owner,
            Normal = string.IsNullOrEmpty(normal) ? null : normal,
            Hs = string.IsNullOrEmpty(hs) ? null : hs,
            Volume = VolumeSteps.Contains(volume) ? volume : 100,
            Spectators = spectators != 2
        };
        _prefs[player.Slot] = loaded;
        return loaded;
    }

    private Catalog? TryGetEntries(CCSPlayerController player)
    {
        try
        {
            var canCache = _reloadEvent != null && !_reloadPending;
            var group = canCache ? GetClientVipGroup(player) : null;
            if (group != null && _catalogs.TryGetValue(group, out var cached)) return cached;
            var entries = new Catalog(GetFeatureValue<List<HitSoundEntry>>(player), canCache);
            if (group != null) _catalogs[group] = entries;
            return entries;
        }
        catch (Exception)
        {
            // Keep temporary user/config failures out of the group cache.
            return null;
        }
    }

    private static void Play(CCSPlayerController source, HitSoundEntry entry, int percent, bool spectators)
    {
        var volume = entry.Volume * percent / 100f;
        if (volume <= 0f) return;
        RecipientFilter? filter = null;
        string? command = null;
        if (entry.Emit.Length > 0)
        {
            if (!source.IsValid) return;
            filter = new RecipientFilter();
            filter.Add(source);
        }
        else
        {
            command = $"playvol {entry.Path} {Math.Clamp(volume, 0f, 1f).ToString("0.##", CultureInfo.InvariantCulture)}";
            source.ExecuteClientCommand(command);
        }
        if (spectators && source.PlayerPawn.Value is { IsValid: true } pawn)
        {
            var sourceSlot = source.Slot;
            var pawnIndex = pawn.Index;
            for (var slot = 0; slot < Server.MaxPlayers; slot++)
            {
                if (slot == sourceSlot) continue;
                var other = Utilities.GetPlayerFromSlot(slot);
                if (other is not { IsValid: true, IsBot: false } ||
                    other.Connected != PlayerConnectedState.Connected || other.PawnIsAlive) continue;
                var target = other.Pawn.Value?.ObserverServices?.ObserverTarget.Value;
                if (target is not { IsValid: true } || target.Index != pawnIndex) continue;
                if (filter != null) filter.Add(other);
                else other.ExecuteClientCommand(command!);
            }
        }
        if (filter != null) source.EmitSound(entry.Emit, filter, volume);
    }
}
