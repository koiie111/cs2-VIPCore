using System.Reflection;
using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using VipCoreApi;

namespace VIP_Tag;

internal sealed class TagConfiguration : IDisposable
{
    private readonly IVipCoreApi _api;
    private readonly EventInfo? _reloadEvent;
    private readonly Action? _reloadHandler;
    private readonly EventInfo? _availabilityEvent;
    private readonly Action _refreshScoreboards;
    public bool Disposed { get; private set; }
    private readonly Dictionary<string, Group> _groups = new(StringComparer.Ordinal);

    public TagConfiguration(IVipCoreApi api, Action refreshScoreboards)
    {
        _api = api;
        _refreshScoreboards = refreshScoreboards;
        var availability = api.GetType().GetEvent("FeatureAvailabilityChanged");
        if (availability?.EventHandlerType == typeof(Action))
        {
            availability.AddEventHandler(api, refreshScoreboards);
            _availabilityEvent = availability;
        }
        // The bundled VipCoreApi.dll predates the optional reload interface.
        var reloadEvent = api.GetType().GetEvent("ConfigReloaded");
        if (reloadEvent?.EventHandlerType != typeof(Action)) return;

        _reloadHandler = () =>
        {
            _groups.Clear();
            refreshScoreboards();
        };
        reloadEvent.AddEventHandler(api, _reloadHandler);
        _reloadEvent = reloadEvent;
    }

    public Group? GetGroup(CCSPlayerController player)
    {
        if (_reloadEvent == null) return new Group(_api);

        try
        {
            var name = _api.GetClientVipGroup(player);
            if (!_groups.TryGetValue(name, out var group))
                _groups.Add(name, group = new Group(_api));
            return group;
        }
        catch (InvalidOperationException)
        {
            // The VIP record can disappear between the access check and lookup.
            return null;
        }
    }

    public void Dispose()
    {
        Disposed = true;
        _availabilityEvent?.RemoveEventHandler(_api, _refreshScoreboards);
        _reloadEvent?.RemoveEventHandler(_api, _reloadHandler);
        _groups.Clear();
    }

    internal sealed class Group(IVipCoreApi api)
    {
        private TagSettings? _tag;
        private Palette? _tagPalette;
        private Palette? _messagePalette;

        public TagSettings? GetTag(CCSPlayerController player)
        {
            if (_tag != null) return _tag;

            try
            {
                var tag = api.GetFeatureValue<TagValue>(player, "Tag");
                return tag == null ? null : _tag = new TagSettings(tag);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or
                InvalidCastException or KeyNotFoundException)
            {
                return null;
            }
        }

        public Palette? GetPalette(CCSPlayerController player, string feature)
        {
            ref var cached = ref (feature == "TagMessageColor" ? ref _messagePalette : ref _tagPalette);
            if (cached != null) return cached;

            try
            {
                var names = api.GetFeatureValue<List<string>>(player, feature);
                return names == null ? null : cached = new Palette(names);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or
                InvalidCastException or KeyNotFoundException)
            {
                return null;
            }
        }
    }

    internal sealed class TagSettings(TagValue value)
    {
        public TagValue Value { get; } = value;
        public ChatColor TagColor { get; } = TagColors.Parse(value.ColorTag);
        public ChatColor NameColor { get; } = TagColors.Parse(value.NameColor);
        public ChatColor MessageColor { get; } = TagColors.Parse(value.MessageColor);
    }

    internal sealed class Palette(List<string> names)
    {
        public List<string> Names { get; } = names;
        public Dictionary<string, ChatColor> Colors { get; } = ParseColors(names);

        private static Dictionary<string, ChatColor> ParseColors(List<string> names)
        {
            var colors = new Dictionary<string, ChatColor>(StringComparer.Ordinal);
            foreach (var name in names)
                if (name != null && !colors.ContainsKey(name))
                    colors.Add(name, TagColors.Parse(name));
            return colors;
        }
    }

    internal readonly record struct ChatColor(char FixedColor, bool UsesTeam)
    {
        public char ForTeam(CsTeam team) => UsesTeam ? ChatColors.ForTeam(team) : FixedColor;
    }
}
