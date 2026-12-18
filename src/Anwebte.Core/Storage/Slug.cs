using System.Globalization;
using System.Text;

namespace Anwebte.Core.Storage;

/// <summary>File-system names from display names: lowercase ASCII, digits and single dashes.</summary>
public static class Slug
{
    const int MaxLength = 60;

    public static string From(string name)
    {
        var folded = new StringBuilder();
        foreach (var ch in name.Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            folded.Append(ch switch
            {
                'ı' => "i", 'ß' => "ss", 'ø' or 'Ø' => "o", 'æ' or 'Æ' => "ae", 'đ' or 'Đ' => "d", 'ł' or 'Ł' => "l",
                _ => char.ToLowerInvariant(ch).ToString(),
            });
        }
        var sb = new StringBuilder();
        foreach (var ch in folded.ToString())
        {
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var slug = sb.ToString().Trim('-');
        if (slug.Length > MaxLength) slug = slug[..MaxLength].TrimEnd('-');
        return slug.Length == 0 ? "untitled" : slug;
    }

    public static string Unique(string desired, Func<string, bool> taken)
    {
        if (!taken(desired)) return desired;
        for (var i = 2; ; i++)
        {
            var candidate = $"{desired}-{i}";
            if (!taken(candidate)) return candidate;
        }
    }
}
