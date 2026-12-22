using System.Globalization;
using System.Text.RegularExpressions;

namespace VIP_Tag;

internal static class VipChatDomains
{
    private const string Label = @"[\p{L}\p{M}\p{Nd}-]+";
    private static readonly Regex Url = new(
        $@"(?<![\p{{L}}\p{{M}}\p{{Nd}}.-])(?:https?://)?(?<host>(?>{Label}(?:\.{Label})+))(?:/[^\s<>""]*)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly IdnMapping Idn = new() { UseStd3AsciiRules = true };
    private static readonly Lazy<HashSet<string>> RootZones = new(LoadRootZones);

    internal static bool ContainsBlockedDomain(string message)
    {
        if (!message.Contains('.')) return false;

        foreach (Match match in Url.Matches(message))
        {
            string host;
            try { host = Idn.GetAscii(match.Groups["host"].Value); }
            catch (ArgumentException) { continue; }

            if (host.Equals("4ill.ru", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".4ill.ru", StringComparison.OrdinalIgnoreCase))
                continue;

            if (RootZones.Value.Contains(host[(host.LastIndexOf('.') + 1)..]))
                return true;
        }

        return false;
    }

    private static HashSet<string> LoadRootZones()
    {
        // Refresh the embedded snapshot from https://data.iana.org/TLD/tlds-alpha-by-domain.txt.
        using var stream = typeof(VipChatDomains).Assembly.GetManifestResourceStream("IanaRootZones.txt")
            ?? throw new InvalidOperationException("The embedded IANA root zone list is missing.");
        using var reader = new StreamReader(stream);
        var zones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && line[0] != '#')
                zones.Add(line);
        }

        return zones;
    }
}
