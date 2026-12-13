using System.Globalization;
using System.Text.RegularExpressions;

namespace StormOverflow.Core.Overflows;

/// <summary>Tidies the free-text receiving water names so the same river can be filtered on.</summary>
public static partial class WatercourseName
{
    public static string? Normalise(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var text = Whitespace().Replace(LeadingBracketedCode().Replace(raw, string.Empty), " ").Trim();
        if (text.Length == 0)
        {
            return null;
        }

        // Only re-case names that are entirely upper case; mixed case is kept as published.
        var hasLower = text.Any(char.IsLower);
        return hasLower ? text : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.ToLowerInvariant());
    }

    [GeneratedRegex(@"^\s*\([A-Za-z]\)\s*")]
    private static partial Regex LeadingBracketedCode();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
