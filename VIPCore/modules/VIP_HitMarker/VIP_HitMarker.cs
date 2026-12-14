using System.Globalization;
using Vector3 = System.Numerics.Vector3;
using System.Text.Json;
using System.Text.Json.Serialization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_HitMarker;

public class VipHitMarker : BasePlugin
{
    public override string ModuleAuthor => "ByDexterTR (original), ported for cs2-VIPCore";
    public override string ModuleName => "[VIP] Hit Marker";
    public override string ModuleVersion => "1.0.1";
    public override string ModuleDescription => "Shows a selectable particle hit marker in front of a VIP player's crosshair";

    private HitMarker? _hitMarker;
    private IVipCoreApi? _api;
    private bool _unloaded;
    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void Load(bool hotReload)
    {
        // Particle files must be precached on map load, so this listener lives on the plugin itself.
        RegisterListener<Listeners.OnServerPrecacheResources>(PrecacheParticles);
        Server.NextWorldUpdate(Initialize);
    }

    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_unloaded || _api != null) return;
        try
        {
            _api = PluginCapability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CSS 1.0.376 throws if no provider has been registered yet.
            return;
        }

        if (_api == null) return;
        // The core-ready event has already fired when loading this module on a live server.
        RegisterFeature();
    }

    private void RegisterFeature()
    {
        if (_api == null || _hitMarker != null) return;
        var feature = new HitMarker(this, _api);
        try
        {
            _api.RegisterFeature(feature, FeatureType.Selectable);
            _hitMarker = feature;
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
        RemoveListener<Listeners.OnServerPrecacheResources>(PrecacheParticles);
        if (_hitMarker is not { } feature) return;

        _hitMarker = null;
        try
        {
            feature.Stop();
        }
        finally
        {
            _api?.UnRegisterFeature(feature);
            _api = null;
        }
    }

    /// <summary>
    /// The core API only exposes group values for a given player, so particle files are collected
    /// straight from vip.json to have them precached before anyone joins.
    /// </summary>
    private void PrecacheParticles(ResourceManifest manifest)
    {
        var dir = _api?.CoreConfigDirectory ?? Path.Combine(Application.RootDirectory, "configs/plugins/VIPCore/");
        var path = Path.Combine(dir, "vip.json");
        if (!File.Exists(path)) return;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Object)
                return;

            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups.EnumerateObject())
            {
                if (group.Value.ValueKind != JsonValueKind.Object ||
                    !group.Value.TryGetProperty("Values", out var values) || values.ValueKind != JsonValueKind.Object ||
                    !values.TryGetProperty(HitMarker.FeatureName, out var entries) || entries.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    AddFile(entry, "particle");
                    AddFile(entry, "headshot");
                }
            }

            void AddFile(JsonElement entry, string key)
            {
                if (entry.TryGetProperty(key, out var file) && file.ValueKind == JsonValueKind.String &&
                    file.GetString() is { Length: > 0 } name)
                    files.Add(name);
            }

            foreach (var file in files)
                manifest.AddResource(file);
        }
        catch (Exception e)
        {
            Logger.LogError("Failed to read particles from {Path}: {Error}", path, e.Message);
        }
    }
}

public class HitMarkerEntry
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";

    /// <summary>Particle file (.vpcf) shown on a normal hit.</summary>
    [JsonPropertyName("particle")] public string Particle { get; set; } = "";

    /// <summary>Optional particle file shown instead on a headshot.</summary>
    [JsonPropertyName("headshot")] public string Headshot { get; set; } = "";

    /// <summary>How long the marker stays, in seconds. Players can override it in the menu.</summary>
    [JsonPropertyName("duration")] public float Duration { get; set; } = 0.25f;

    /// <summary>Distance from the eyes along the view direction. Players can override it in the menu.</summary>
    [JsonPropertyName("distance")] public float Distance { get; set; } = 60f;

    /// <summary>Sideways shift relative to the view direction (positive = right).</summary>
    [JsonPropertyName("offset_x")] public float OffsetX { get; set; }

    /// <summary>Vertical shift (positive = up).</summary>
    [JsonPropertyName("offset_y")] public float OffsetY { get; set; }
}

public class HitMarker : VipFeatureBase
{
    public const string FeatureName = "HitMarker";
    private const string CookieKey = "hitmarker_prefs";
    private const string Off = "off";
    private const int SlotCapacity = 128;

    private static readonly float[] DurationSteps = { 0.1f, 0.15f, 0.25f, 0.4f, 0.6f, 1f };
    private static readonly float[] DistanceSteps = { 0f, 30f, 45f, 60f, 80f, 100f, 130f, 160f };
    private static readonly float[] OffsetSteps = { -40f, -30f, -20f, -10f, 0f, 10f, 20f, 30f, 40f };

    private static ConVar? _cvFfa;

    private static readonly JsonSerializerOptions PrefsJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Per-player settings, stored as one JSON cookie. A null value means "use the config default".</summary>
    private class Prefs
    {
        /// <summary>null = never chosen (disabled by default), "off" = disabled, otherwise an entry name.</summary>
        [JsonPropertyName("m")] public string? Marker { get; set; }
        [JsonPropertyName("hs")] public bool Headshot { get; set; } = true;
        [JsonPropertyName("sp")] public bool Spectators { get; set; } = true;
        [JsonPropertyName("t")] public float? Duration { get; set; }
        [JsonPropertyName("d")] public float? Distance { get; set; }
        [JsonPropertyName("x")] public float? OffsetX { get; set; }
        [JsonPropertyName("y")] public float? OffsetY { get; set; }
    }

    private class Live
    {
        public required CParticleSystem Particle;
        public required CCSPlayerController Owner;
        public required float Distance;
        public required float OffsetX;
        public required float OffsetY;
        public required uint PawnHandle;
        public required UInt128 Viewers;
        public double ExpiresAt;
        public bool Started;
    }

    private readonly record struct Snapshot(uint Index, int Slot, uint Owner, uint Pawn, UInt128 Viewers);

    private readonly BasePlugin _plugin;
    private readonly (uint Owner, Prefs? Value)[] _prefs = new (uint, Prefs?)[SlotCapacity];
    private readonly Live?[] _active = new Live?[SlotCapacity];
    private readonly List<CParticleSystem> _retiring = new();
    private readonly Snapshot[] _snapshot = new Snapshot[SlotCapacity];
    private readonly Listeners.OnTick _tick;
    private readonly Listeners.CheckTransmit _transmit;
    private UInt128 _activeSlots;
    private UInt128 _creatingSlots;
    private uint _roundGeneration;
    private bool _roundCleanup;
    private bool _tickRegistered;
    private bool _transmitRegistered;
    private bool _idleCheckQueued;
    private uint _mapGeneration;
    private bool _mapEnding;
    private bool _stopped;

    private static bool ValidSlot(int slot) => (uint)slot < SlotCapacity;
    private static UInt128 Bit(int slot) => UInt128.One << slot;

    private static int TakeSlot(ref UInt128 slots)
    {
        var slot = (int)UInt128.TrailingZeroCount(slots);
        slots &= slots - UInt128.One;
        return slot;
    }

    public override string Feature => FeatureName;

    public HitMarker(BasePlugin plugin, IVipCoreApi api) : base(api)
    {
        _plugin = plugin;
        _tick = OnTick;
        _transmit = OnCheckTransmit;

        try
        {
            plugin.RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt);
            plugin.RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath);
            plugin.RegisterEventHandler<EventRoundEnd>(OnRoundEnd);
            plugin.RegisterListener<Listeners.OnMapStart>(OnMapStart);
            plugin.RegisterListener<Listeners.OnMapEnd>(OnMapEnd);
            plugin.RegisterListener<Listeners.OnClientPutInServer>(ForgetSlot);
            plugin.RegisterListener<Listeners.OnClientDisconnectPost>(ForgetSlot);
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        Api.OnPlayerSpawn -= OnPlayerSpawn;
        Api.PlayerLoaded -= OnPlayerLoaded;
        Api.PlayerRemoved -= OnPlayerRemoved;
        _plugin.DeregisterEventHandler<EventPlayerHurt>(OnPlayerHurt);
        _plugin.DeregisterEventHandler<EventPlayerDeath>(OnPlayerDeath);
        _plugin.DeregisterEventHandler<EventRoundEnd>(OnRoundEnd);
        _plugin.RemoveListener<Listeners.OnMapStart>(OnMapStart);
        _plugin.RemoveListener<Listeners.OnMapEnd>(OnMapEnd);
        _plugin.RemoveListener<Listeners.OnClientPutInServer>(ForgetSlot);
        _plugin.RemoveListener<Listeners.OnClientDisconnectPost>(ForgetSlot);
        try
        {
            RemoveAll();
        }
        finally
        {
            StopHotListeners();
            _retiring.Clear();
            Array.Clear(_prefs);
        }
    }

    private HookResult OnPlayerDeath(EventPlayerDeath ev, GameEventInfo info)
    {
        Remove(ev.Userid?.Slot ?? -1);
        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd ev, GameEventInfo info)
    {
        _roundGeneration++;
        if (_roundCleanup) return HookResult.Continue;
        _roundCleanup = true;
        try { RemoveAll(); }
        finally { _roundCleanup = false; }
        return HookResult.Continue;
    }

    private void OnMapEnd()
    {
        _mapEnding = true;
        RemoveAll();
        // Keep deferred removals filtered until map shutdown actually invalidates them.
        QueueIdleCheck();
    }

    private void OnMapStart(string map)
    {
        _mapGeneration++;
        _mapEnding = false;
        _idleCheckQueued = false;
        Array.Clear(_prefs);
        // Objects from the old map must never be resolved in the new world.
        Array.Clear(_active);
        _activeSlots = 0;
        _retiring.Clear();
        StopHotListeners();
    }

    private void ForgetSlot(int slot)
    {
        if (!ValidSlot(slot)) return;
        _prefs[slot] = default;
        Remove(slot);
        // A newly connected player must not inherit a bit in an older marker's snapshot.
        var bit = ~Bit(slot);
        for (var slots = _activeSlots; slots != 0;)
            _active[TakeSlot(ref slots)]!.Viewers &= bit;
    }

    public override void OnPlayerLoaded(CCSPlayerController player, string group)
    {
        var slot = player.Slot;
        if (ValidSlot(slot)) _prefs[slot] = default;
    }

    public override void OnPlayerRemoved(CCSPlayerController player, string group)
    {
        var slot = player.Slot;
        if (!ValidSlot(slot)) return;
        _prefs[slot] = default;
        Remove(slot);
    }

    // ---- hit --------------------------------------------------------------------------------

    private HookResult OnPlayerHurt(EventPlayerHurt ev, GameEventInfo info)
    {
        if (_stopped) return HookResult.Continue;

        var attacker = ev.Attacker;
        var victim = ev.Userid;
        if (attacker is not { IsValid: true, IsBot: false } || victim is not { IsValid: true })
            return HookResult.Continue;
        var slot = attacker.Slot;
        if (!ValidSlot(slot) || slot == victim.Slot) return HookResult.Continue;

        // Burning ticks would respawn the marker every few frames.
        if (ev.Weapon == "inferno" || !HasAccess(attacker)) return HookResult.Continue;

        var prefs = Load(attacker, slot);
        if (!HasSelection(prefs)) return HookResult.Continue;

        if (victim.Team == attacker.Team)
        {
            _cvFfa ??= ConVar.Find("mp_teammates_are_enemies");
            if (_cvFfa?.GetPrimitiveValue<bool>() != true) return HookResult.Continue;
        }

        var entries = ReadEntries(attacker);
        if (entries == null || Current(prefs, entries) is not { } entry) return HookResult.Continue;

        Show(attacker, slot, prefs, entry, ev.Hitgroup == (int)HitGroup_t.HITGROUP_HEAD);
        return HookResult.Continue;
    }

    // ---- menu -------------------------------------------------------------------------------

    private delegate void MenuAction(CCSPlayerController player, int slot, Prefs prefs, List<HitMarkerEntry> entries);

    // A menu option can outlive the module, the player session, or the configuration it displayed.
    private void AddOption(IMenu menu, CCSPlayerController player, string title, MenuAction action, bool disabled = false)
    {
        var owner = player.EntityHandle.Raw;
        var map = _mapGeneration;
        menu.AddMenuOption(title, (controller, _) =>
        {
            if (_stopped || _mapEnding || map != _mapGeneration || !controller.IsValid || controller.EntityHandle.Raw != owner) return;
            var slot = controller.Slot;
            if (!ValidSlot(slot) || !HasAccess(controller) || ReadEntries(controller) is not { } entries) return;
            action(controller, slot, Load(controller, slot), entries);
        }, disabled);
    }

    public override void OnSelectItem(CCSPlayerController player, FeatureState state)
    {
        if (_stopped || !player.IsValid) return;
        var slot = player.Slot;
        if (!ValidSlot(slot) || !HasAccess(player) || ReadEntries(player) is not { } entries) return;
        OpenSettings(player, slot, Load(player, slot), entries);
    }

    private void OpenSettings(CCSPlayerController player, int slot, Prefs prefs, List<HitMarkerEntry> entries)
    {
        var entry = Current(prefs, entries);
        var menu = CreateMenu(GetTranslatedText(Feature));
        AddOption(menu, player, GetTranslatedText("hitmarker.Marker", entry?.Name ?? GetTranslatedText("hitmarker.Disable")), OpenMarkers);

        if (entry != null)
        {
            if (HasHeadshot(entries))
                AddOption(menu, player, GetTranslatedText("hitmarker.Headshot", YesNo(prefs.Headshot)), (controller, s, p, current) =>
                {
                    if (HasSelection(p) && HasHeadshot(current))
                    {
                        p.Headshot = !p.Headshot;
                        Save(controller, p);
                    }
                    OpenSettings(controller, s, p, current);
                });

            AddOption(menu, player, GetTranslatedText("hitmarker.Duration", Format(prefs.Duration ?? entry.Duration)),
                (controller, s, p, current) =>
                {
                    if (Current(p, current) is { } selected)
                    {
                        p.Duration = Next(DurationSteps, p.Duration ?? selected.Duration);
                        Save(controller, p);
                        Show(controller, s, p, selected, false);
                    }
                    OpenSettings(controller, s, p, current);
                });

            AddOption(menu, player, GetTranslatedText("hitmarker.Position"), OpenPosition);
            AddOption(menu, player, GetTranslatedText("hitmarker.Spectators", YesNo(prefs.Spectators)), (controller, s, p, current) =>
            {
                if (HasSelection(p))
                {
                    p.Spectators = !p.Spectators;
                    Save(controller, p);
                }
                OpenSettings(controller, s, p, current);
            });

            AddOption(menu, player, GetTranslatedText("hitmarker.Preview"), (controller, s, p, current) =>
            {
                Preview(controller, s, p, current);
                OpenSettings(controller, s, p, current);
            });
        }

        menu.Open(player);
    }

    private static bool HasHeadshot(List<HitMarkerEntry> entries) => entries.Exists(static e => !string.IsNullOrEmpty(e.Headshot));

    private void OpenMarkers(CCSPlayerController player, int slot, Prefs prefs, List<HitMarkerEntry> entries)
    {
        var current = Current(prefs, entries)?.Name ?? Off;
        var menu = CreateMenu(GetTranslatedText("hitmarker.Select"));

        AddOption(menu, player, GetTranslatedText("hitmarker.Disable"), (controller, s, p, _) =>
        {
            Remove(s);
            p.Marker = Off;
            Save(controller, p);
            PrintToChat(controller, GetTranslatedText("hitmarker.Off"));
        }, current == Off);

        foreach (var entry in entries)
        {
            var name = entry.Name;
            AddOption(menu, player, name, (controller, s, p, latest) =>
            {
                if (!latest.Exists(e => e.Name == name))
                {
                    OpenMarkers(controller, s, p, latest);
                    return;
                }
                p.Marker = name;
                Save(controller, p);
                PrintToChat(controller, GetTranslatedText("hitmarker.On", name));
                Preview(controller, s, p, latest);
            }, current == name);
        }

        menu.Open(player);
    }

    private void OpenPosition(CCSPlayerController player, int slot, Prefs prefs, List<HitMarkerEntry> entries)
    {
        var entry = Current(prefs, entries);
        if (entry == null)
        {
            OpenSettings(player, slot, prefs, entries);
            return;
        }

        var menu = CreateMenu(GetTranslatedText("hitmarker.Position"));
        void AddPositionOption(string title, Action<Prefs, HitMarkerEntry> change) =>
            AddOption(menu, player, title, (controller, s, p, latest) =>
            {
                if (Current(p, latest) is { } selected)
                {
                    change(p, selected);
                    Save(controller, p);
                    Show(controller, s, p, selected, false);
                }
                OpenPosition(controller, s, p, latest);
            });

        AddPositionOption(GetTranslatedText("hitmarker.Distance", Format(prefs.Distance ?? entry.Distance)),
            static (p, e) => p.Distance = Next(DistanceSteps, p.Distance ?? e.Distance));
        AddPositionOption(GetTranslatedText("hitmarker.OffsetX", Format(prefs.OffsetX ?? entry.OffsetX)),
            static (p, e) => p.OffsetX = Next(OffsetSteps, p.OffsetX ?? e.OffsetX));
        AddPositionOption(GetTranslatedText("hitmarker.OffsetY", Format(prefs.OffsetY ?? entry.OffsetY)),
            static (p, e) => p.OffsetY = Next(OffsetSteps, p.OffsetY ?? e.OffsetY));
        AddPositionOption(GetTranslatedText("hitmarker.Reset"), static (p, _) => p.Distance = p.OffsetX = p.OffsetY = null);
        menu.Open(player);
    }

    private string YesNo(bool value) => GetTranslatedText(value ? "hitmarker.Yes" : "hitmarker.No");

    private static string Format(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The first step above <paramref name="current"/>, wrapping to the first one.</summary>
    private static float Next(float[] steps, float current)
    {
        foreach (var step in steps)
            if (step > current + 0.001f)
                return step;
        return steps[0];
    }

    // ---- settings ---------------------------------------------------------------------------

    private Prefs Load(CCSPlayerController player, int slot)
    {
        var owner = player.EntityHandle.Raw;
        var cached = _prefs[slot];
        if (cached.Owner == owner && cached.Value != null) return cached.Value;

        var loaded = new Prefs();
        var raw = GetPlayerCookie<string>(player.SteamID, CookieKey);
        if (!string.IsNullOrEmpty(raw))
        {
            try
            {
                loaded = JsonSerializer.Deserialize<Prefs>(raw, PrefsJson) ?? loaded;
            }
            catch (JsonException)
            {
                // A damaged cookie falls back to the defaults.
            }
        }

        _prefs[slot] = (owner, loaded);
        return loaded;
    }

    private void Save(CCSPlayerController player, Prefs prefs) =>
        SetPlayerCookie(player.SteamID, CookieKey, JsonSerializer.Serialize(prefs, PrefsJson));

    private static bool HasSelection(Prefs prefs) =>
        !string.IsNullOrEmpty(prefs.Marker) && prefs.Marker != Off;

    /// <summary>
    /// The entry explicitly picked by the player, falling back to the first group entry if it was removed.
    /// Null when disabled or when the player has never selected a marker.
    /// </summary>
    private static HitMarkerEntry? Current(Prefs prefs, List<HitMarkerEntry> entries)
    {
        if (!HasSelection(prefs)) return null;
        foreach (var entry in entries)
            if (entry.Name == prefs.Marker) return entry;
        return entries[0];
    }

    private bool HasAccess(CCSPlayerController player) =>
        IsClientVip(player) && PlayerHasFeature(player) && GetPlayerFeatureState(player) == FeatureState.Enabled;

    private List<HitMarkerEntry>? ReadEntries(CCSPlayerController player)
    {
        try
        {
            var entries = GetFeatureValue<List<HitMarkerEntry>>(player);
            if (entries == null) return null;
            entries.RemoveAll(static e => e == null || string.IsNullOrEmpty(e.Name) || string.IsNullOrEmpty(e.Particle));
            return entries.Count > 0 ? entries : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- marker -----------------------------------------------------------------------------

    /// <summary>Shows the normal-hit marker so settings can be judged by eye.</summary>
    private void Preview(CCSPlayerController player, int slot, Prefs prefs, List<HitMarkerEntry> entries)
    {
        if (Current(prefs, entries) is { } entry) Show(player, slot, prefs, entry, false);
    }

    private void Show(CCSPlayerController player, int slot, Prefs prefs, HitMarkerEntry entry, bool headshot)
    {
        if (_stopped || _mapEnding || _roundCleanup) return;
        var bit = Bit(slot);
        if ((_creatingSlots & bit) != 0) return;
        _creatingSlots |= bit;
        try
        {
            CreateMarker(player, slot, prefs, entry, headshot);
        }
        finally
        {
            _creatingSlots &= ~bit;
        }
    }

    private void CreateMarker(CCSPlayerController player, int slot, Prefs prefs, HitMarkerEntry entry, bool headshot)
    {
        var map = _mapGeneration;
        var round = _roundGeneration;
        var pawn = player.PlayerPawn.Value;
        if (pawn is not { IsValid: true } || pawn.AbsOrigin is not { } origin) return;

        var file = headshot && prefs.Headshot && !string.IsNullOrEmpty(entry.Headshot) ? entry.Headshot : entry.Particle;
        var duration = MathF.Max(prefs.Duration ?? entry.Duration, 0.05f);
        if (!float.IsFinite(duration)) duration = 0.25f;
        var pawnHandle = pawn.EntityHandle.Raw;
        var viewers = Bit(slot);
        if (prefs.Spectators)
        {
            foreach (var other in Utilities.GetPlayers())
            {
                if (!other.IsValid) continue;
                var viewerSlot = other.Slot;
                if (!ValidSlot(viewerSlot) || viewerSlot == slot) continue;
                if (ObservedPawn(other) == pawnHandle) viewers |= Bit(viewerSlot);
            }
        }

        bool ContextUnchanged() => !_stopped && !_mapEnding && map == _mapGeneration && round == _roundGeneration &&
            ReferenceEquals(_prefs[slot].Value, prefs);
        bool SamePawn() => player.IsValid && player.PlayerPawn.Raw == pawnHandle && pawn.IsValid;

        Remove(slot, checkIdle: false);
        // Bound retirement tracking by the native edict limit even if deletion is delayed.
        if (!ContextUnchanged() || _retiring.Count >= Utilities.MaxEdicts - SlotCapacity)
        {
            QueueIdleCheck();
            return;
        }

        var particle = Utilities.CreateEntityByName<CParticleSystem>("info_particle_system");
        if (particle is not { IsValid: true })
        {
            QueueIdleCheck();
            return;
        }
        if (!ContextUnchanged() || !SamePawn())
        {
            if (map == _mapGeneration) particle.Remove(); // Not spawned or started yet.
            QueueIdleCheck();
            return;
        }

        var live = new Live
        {
            Particle = particle,
            Owner = player,
            PawnHandle = pawnHandle,
            Distance = MathF.Max(prefs.Distance ?? entry.Distance, 0f),
            OffsetX = prefs.OffsetX ?? entry.OffsetX,
            OffsetY = prefs.OffsetY ?? entry.OffsetY,
            Viewers = viewers
        };
        _active[slot] = live;
        _activeSlots |= Bit(slot);

        try
        {
            StartHotListeners();
            particle.EffectName = file;
            particle.StartActive = true;
            UpdatePose(pawn, origin, live);
            particle.DispatchSpawn();
            // Native spawn/input can invoke other plugins before this method resumes.
            if (!ReferenceEquals(_active[slot], live) || !ContextUnchanged() || !particle.IsValid) return;
            particle.AcceptInput("Start");
            if (!ReferenceEquals(_active[slot], live) || !ContextUnchanged() || !SamePawn() || !particle.IsValid) return;
            live.ExpiresAt = Server.TickedTime + duration;
            live.Started = true;
        }
        finally
        {
            if (!live.Started && ReferenceEquals(_active[slot], live)) Remove(slot);
        }
    }

    private static uint? ObservedPawn(CCSPlayerController viewer)
    {
        if (viewer.IsBot || viewer.PawnIsAlive) return null;
        if (viewer.Pawn.Value is not { IsValid: true } pawn) return null;
        var target = pawn.ObserverServices?.ObserverTarget.Value;
        return target is { IsValid: true } ? target.EntityHandle.Raw : null;
    }

    private static void UpdatePose(CCSPlayerPawn pawn, Vector origin, Live live)
    {
        var view = pawn.ViewOffset;
        var eye = pawn.EyeAngles;
        var angles = new Vector3(eye.X, eye.Y, eye.Z);
        var pitch = angles.X * (MathF.PI / 180f);
        var yaw = angles.Y * (MathF.PI / 180f);
        float cp = MathF.Cos(pitch), sp = MathF.Sin(pitch);
        float cy = MathF.Cos(yaw), sy = MathF.Sin(yaw);

        live.Particle.Teleport(new Vector3(
            origin.X + view.X + cp * cy * live.Distance + sy * live.OffsetX,
            origin.Y + view.Y + cp * sy * live.Distance - cy * live.OffsetX,
            origin.Z + view.Z - sp * live.Distance + live.OffsetY), angles, Vector3.Zero);
    }

    private void StartHotListeners()
    {
        if (!_transmitRegistered)
        {
            _plugin.RegisterListener(_transmit);
            _transmitRegistered = true;
        }
        if (!_tickRegistered)
        {
            _plugin.RegisterListener(_tick);
            _tickRegistered = true;
        }
    }

    private void StopHotListeners()
    {
        if (_tickRegistered)
        {
            _plugin.RemoveListener(_tick);
            _tickRegistered = false;
        }
        if (_transmitRegistered)
        {
            _plugin.RemoveListener(_transmit);
            _transmitRegistered = false;
        }
    }

    private void QueueIdleCheck()
    {
        if (_stopped || _activeSlots != 0 || _retiring.Count != 0 || _idleCheckQueued ||
            (!_tickRegistered && !_transmitRegistered)) return;
        _idleCheckQueued = true;
        var map = _mapGeneration;
        // Removing during OnTick would mutate CSS's callback list while it is dispatching.
        Server.NextWorldUpdate(() =>
        {
            if (_stopped || map != _mapGeneration) return;
            _idleCheckQueued = false;
            if (_activeSlots == 0 && _retiring.Count == 0) StopHotListeners();
        });
    }

    private void OnTick()
    {
        if (_stopped) return;
        if (_retiring.Count != 0) _retiring.RemoveAll(static particle => !particle.IsValid);
        if (_activeSlots != 0)
        {
            var now = Server.TickedTime;
            for (var slots = _activeSlots; slots != 0;)
            {
                var slot = TakeSlot(ref slots);
                var live = _active[slot];
                if (live is not { Started: true }) continue;
                if (now >= live.ExpiresAt || !live.Particle.IsValid)
                {
                    Remove(slot, checkIdle: false);
                    continue;
                }

                var pawn = live.Owner.IsValid ? live.Owner.PlayerPawn.Value : null;
                if (pawn is not { IsValid: true } || pawn.EntityHandle.Raw != live.PawnHandle)
                {
                    Remove(slot, checkIdle: false);
                    continue;
                }

                if (pawn.AbsOrigin is { } origin) UpdatePose(pawn, origin, live);
            }
        }
        QueueIdleCheck();
    }

    private void OnCheckTransmit(CCheckTransmitInfoList infoList)
    {
        if (_activeSlots == 0 && _retiring.Count == 0) return;

        // Validate the full entity identity once per snapshot, not once per recipient.
        var length = 0;
        UInt128 spectators = 0;
        for (var slots = _activeSlots; slots != 0;)
        {
            var slot = TakeSlot(ref slots);
            var live = _active[slot]!;
            if (!live.Particle.IsValid) continue;
            var viewers = live.Started && live.Owner.IsValid ? live.Viewers : 0;
            spectators |= viewers & ~Bit(slot);
            _snapshot[length++] = new(live.Particle.Index, slot, live.Owner.EntityHandle.Raw, live.PawnHandle, viewers);
        }

        // Retiring entries are rare, but can still have a transmit bit before the engine deletes them.
        // Compact the valid ones once, then use their indices for every recipient.
        if (_retiring.Count != 0) _retiring.RemoveAll(static particle => !particle.IsValid);
        var count = infoList.Count;
        for (var i = 0; i < count; i++)
        {
            var (info, viewer) = infoList[i];
            // In CSS 1.0.376/381 CFixedBitVecBase wraps one native pointer. Remove does not
            // check it for null. Only broadcast/replay rows may supply the second vector.
            var hasForcedMask = System.Runtime.CompilerServices.Unsafe.BitCast<CFixedBitVecBase, nint>(info.TransmitAlways) != 0;
            var slot = viewer is { IsValid: true } ? viewer.Slot : -1;
            var bit = ValidSlot(slot) ? Bit(slot) : 0;
            uint? target = (spectators & bit) != 0 ? ObservedPawn(viewer!) : null;
            uint? owner = bit != 0 ? viewer!.EntityHandle.Raw : null;
            for (var j = 0; j < length; j++)
            {
                var marker = _snapshot[j];
                var allowed = (marker.Viewers & bit) != 0 &&
                    (slot == marker.Slot ? owner == marker.Owner : target == marker.Pawn);
                if (allowed) continue;
                info.TransmitEntities.Remove((int)marker.Index);
                if (hasForcedMask) info.TransmitAlways.Remove((int)marker.Index);
            }
            foreach (var particle in _retiring)
            {
                var index = (int)particle.Index;
                info.TransmitEntities.Remove(index);
                if (hasForcedMask) info.TransmitAlways.Remove(index);
            }
        }
    }

    private void RemoveAll()
    {
        for (var slots = _activeSlots; slots != 0;)
        {
            var slot = TakeSlot(ref slots);
            try { Remove(slot, checkIdle: false); }
            catch (Exception error)
            {
                _plugin.Logger.LogError(error, "Failed to remove the hit marker for slot {Slot}", slot);
            }
        }
        QueueIdleCheck();
    }

    private void Remove(int slot, bool checkIdle = true)
    {
        if (!ValidSlot(slot) || _active[slot] is not { } live) return;
        _active[slot] = null;
        _activeSlots &= ~Bit(slot);
        var particle = live.Particle;
        if (particle.IsValid)
        {
            _retiring.Add(particle);
            try
            {
                particle.AcceptInput("DestroyImmediately");
            }
            finally
            {
                if (particle.IsValid) particle.Remove();
            }
        }
        if (checkIdle) QueueIdleCheck();
    }
}
