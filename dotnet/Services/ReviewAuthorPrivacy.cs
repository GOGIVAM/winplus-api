namespace Backend.Services;

/// <summary>
/// Nom de l'auteur d'un avis montré au public (sans connexion) : prénom et initiale du nom, jamais de photo.
/// Les auteurs sont souvent des élèves mineurs (audit des accès du 30/11 : nom complet et avatar exposés
/// sur les avis des répétiteurs et des sujets).
/// </summary>
public static class ReviewAuthorPrivacy
{
    /// <summary>« Thierry T. » ; prénom seul sans nom ; null si l'auteur n'a ni prénom ni nom.</summary>
    public static string? PublicName(string? firstName, string? lastName)
    {
        var first = (firstName ?? "").Trim();
        var last = (lastName ?? "").Trim();
        var initial = last.Length > 0 ? char.ToUpperInvariant(last[0]) + "." : "";
        var name = $"{first} {initial}".Trim();
        return name.Length > 0 ? name : null;
    }

    /// <summary>
    /// Forum (audit du 30/11) : élèves, parents et autres comptes en « Prénom I. » ; les professeurs, établissements
    /// et administrateurs, qui y interviennent à titre professionnel (badges vérifiés, fiche de répétiteur déjà
    /// publique), gardent leur nom complet.
    /// </summary>
    public static string? ForumName(string? firstName, string? lastName, string? role)
    {
        if (role is "teacher" or "institution" or "admin")
        {
            var full = $"{(firstName ?? "").Trim()} {(lastName ?? "").Trim()}".Trim();
            return full.Length > 0 ? full : null;
        }
        return PublicName(firstName, lastName);
    }
}
