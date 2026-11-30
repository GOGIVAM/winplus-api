using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Backend.Utils;

/// <summary>
/// Slug décoratif d'une adresse publique (plan UUID, lot 1, demande SEO de frontend-8f) : minuscules, sans accents,
/// mots séparés par des tirets, 80 caractères au plus. Il n'identifie rien (l'adresse porte aussi le PublicId) :
/// l'API ne le résout jamais. Même règle que le remplissage SQL de SQL_PublicId_1_Catalogue.sql.
/// </summary>
public static partial class Slugs
{
    public const int MaxLength = 80;

    public static string FromTitle(string? title)
    {
        var text = (title ?? string.Empty).ToLowerInvariant()
            .Replace("œ", "oe").Replace("æ", "ae").Replace("ß", "ss");
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        var slug = NonAlphanumeric().Replace(sb.ToString().Normalize(NormalizationForm.FormC), "-").Trim('-');
        if (slug.Length > MaxLength) slug = slug[..MaxLength].Trim('-');
        return slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlphanumeric();
}
