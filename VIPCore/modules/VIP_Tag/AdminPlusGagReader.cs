using System.Text.Json;
using System.Text.Json.Serialization;

namespace VIP_Tag;

/// <summary>Reads AdminPlus gag records, including the GAG component of a silence.</summary>
public sealed class AdminPlusGagReader(string filePath)
{
    private DateTime? _lastWriteUtc;
    private Dictionary<ulong, DateTime> _gags = new();
    private readonly object _lock = new();

    public bool FileExists => File.Exists(filePath);

    public bool IsGagged(ulong steamId64)
    {
        lock (_lock)
        {
            RefreshIfChanged();
            return _gags.TryGetValue(steamId64, out var end) &&
                (end == DateTime.MaxValue || end > DateTime.Now);
        }
    }

    private void RefreshIfChanged()
    {
        try
        {
            // A missing file has the Windows epoch as its last-write timestamp.
            var writeUtc = File.GetLastWriteTimeUtc(filePath);
            if (writeUtc == _lastWriteUtc) return;
            if (writeUtc == DateTime.FromFileTimeUtc(0))
            {
                Clear();
                return;
            }

            using var stream = File.OpenRead(filePath);
            var records = JsonSerializer.Deserialize<List<CommunicationPunishment>>(stream);
            if (records == null) return;

            var gags = new Dictionary<ulong, DateTime>();
            foreach (var record in records)
            {
                if (record == null) return;
                if (!string.Equals(record.Type, "GAG", StringComparison.OrdinalIgnoreCase)) continue;
                var end = record.Duration == 0 ? DateTime.MaxValue : record.EndTime;
                if (!gags.TryGetValue(record.SteamID, out var previous) || end > previous)
                    gags[record.SteamID] = end;
            }

            _gags = gags;
            _lastWriteUtc = writeUtc;
        }
        catch (FileNotFoundException)
        {
            Clear();
        }
        catch (DirectoryNotFoundException)
        {
            Clear();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Keep the last complete snapshot and retry on the next message.
        }
    }

    private void Clear()
    {
        _gags.Clear();
        _lastWriteUtc = null;
    }

    private sealed class CommunicationPunishment
    {
        [JsonPropertyName("SteamID")] public ulong SteamID { get; set; }
        [JsonPropertyName("Type")] public string Type { get; set; } = string.Empty;
        [JsonPropertyName("Duration")] public int Duration { get; set; }
        [JsonPropertyName("EndTime")] public DateTime EndTime { get; set; }
    }
}
