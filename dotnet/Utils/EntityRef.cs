using System.Globalization;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Utils;

/// <summary>
/// Référence à une entité reçue d'un client pendant la transition vers les identifiants publics (plan UUID) :
/// soit l'ancien identifiant entier, soit le nouvel identifiant public (uuid). Voir <see cref="IHasPublicId"/>.
///
/// Les routes migrées déclarent <c>{id}</c> (chaîne) au lieu de <c>{id:int}</c> et résolvent ainsi :
/// <code>
/// if (!EntityRef.TryParse(id, out var reference)) return NotFound();
/// var subject = await _db.Subjects.WhereRef(reference).FirstOrDefaultAsync();
/// </code>
/// Un texte qui n'est ni un entier positif ni un uuid est rejeté (404) sans requête en base.
/// </summary>
public readonly record struct EntityRef
{
    /// <summary>Identifiant entier (ancienne forme), ou null pour un identifiant public.</summary>
    public int? Id { get; }

    /// <summary>Identifiant public (uuid), ou null pour l'ancienne forme entière.</summary>
    public Guid? PublicId { get; }

    private EntityRef(int? id, Guid? publicId) { Id = id; PublicId = publicId; }

    public static EntityRef FromId(int id) => new(id, null);

    public static EntityRef FromPublicId(Guid publicId) => new(null, publicId);

    /// <summary>
    /// Entier strictement positif (chiffres seuls, sans signe ni espace intérieur) ou uuid (avec ou sans tirets,
    /// casse indifférente) ; les espaces autour sont ignorés. L'uuid nul est refusé.
    /// </summary>
    public static bool TryParse(string? raw, out EntityRef reference)
    {
        reference = default;
        var s = (raw ?? string.Empty).Trim();
        if (s.Length == 0) return false;

        if (s.Length <= 10 && s.All(char.IsAsciiDigit)
            && int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
        {
            reference = FromId(id);
            return true;
        }

        if ((Guid.TryParseExact(s, "D", out var guid) || Guid.TryParseExact(s, "N", out guid)) && guid != Guid.Empty)
        {
            reference = FromPublicId(guid);
            return true;
        }
        return false;
    }

    public override string ToString() => PublicId?.ToString() ?? Id?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
}

/// <summary>
/// Contrainte de route <c>{id:entityref}</c> : remplace <c>{id:int}</c> sur une route migrée. Elle accepte
/// exactement ce que lit <see cref="EntityRef.TryParse"/> (entier positif ou uuid) et rejette le reste au routage
/// (404), ce qui garde la sémantique et l'ordre de résolution des routes actuelles (un segment littéral comme
/// « popular » ne peut toujours pas être pris pour un identifiant). Enregistrée dans Program.cs.
/// </summary>
public sealed class EntityRefRouteConstraint : Microsoft.AspNetCore.Routing.IRouteConstraint
{
    public const string Name = "entityref";

    public bool Match(Microsoft.AspNetCore.Http.HttpContext? httpContext, Microsoft.AspNetCore.Routing.IRouter? route,
        string routeKey, Microsoft.AspNetCore.Routing.RouteValueDictionary values, Microsoft.AspNetCore.Routing.RouteDirection routeDirection)
        => values.TryGetValue(routeKey, out var value)
           && EntityRef.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out _);
}

public static class EntityRefHttpExtensions
{
    /// <summary>
    /// Identifiant entier du compte désigné par une route (entier ou uuid), pour les routes de relation
    /// (parent -> enfant, professeur -> élève) : la résolution ne fait que fournir l'id, sans aucun filtre
    /// (comptes supprimés compris, comme l'entier qui ne faisait aucune requête) ; le contrôle de lien de
    /// l'action s'applique ensuite exactement comme avant. Null si la référence est invalide ou inconnue (404).
    /// </summary>
    public static async Task<int?> ResolveUserRefAsync(this Microsoft.AspNetCore.Http.HttpContext http, string? raw)
    {
        if (!EntityRef.TryParse(raw, out var reference)) return null;
        if (reference.Id is { } id) return id;
        var db = (Backend.Data.ApplicationDbContext)http.RequestServices.GetService(typeof(Backend.Data.ApplicationDbContext))!;
        return await db.Users.IgnoreQueryFilters().ResolveIdAsync(reference);
    }

    /// <summary>
    /// Compte d'un tuteur désigné par une route publique du tutorat (fiche, calendrier, avis) : l'entier reste
    /// l'identifiant du COMPTE du tuteur (ancienne forme, rendue sans requête) ; l'uuid est l'identifiant public du
    /// PROFIL tuteur (celui que portent la fiche et la recherche), traduit en compte. Aucun filtre : l'action garde ses
    /// propres règles (profil actif, etc.). Null si la référence est invalide ou inconnue (404).
    /// </summary>
    public static async Task<int?> ResolveTutorUserRefAsync(this Microsoft.AspNetCore.Http.HttpContext http, string? raw)
    {
        if (!EntityRef.TryParse(raw, out var reference)) return null;
        if (reference.Id is { } id) return id;
        var db = (Backend.Data.ApplicationDbContext)http.RequestServices.GetService(typeof(Backend.Data.ApplicationDbContext))!;
        return await db.TutorProfiles.IgnoreQueryFilters()
            .Where(p => p.PublicId == reference.PublicId)
            .Select(p => (int?)p.UserId)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// Identifiant entier de l'entité désignée par une route (entier ou uuid), quelle qu'elle soit : même règle que
    /// <see cref="ResolveUserRefAsync"/> (aucun filtre, l'action garde ses propres contrôles). Exemple :
    /// <c>await HttpContext.ResolveRefAsync(idRef, db =&gt; db.TutorBookings)</c>.
    /// </summary>
    public static async Task<int?> ResolveRefAsync<T>(this Microsoft.AspNetCore.Http.HttpContext http, string? raw,
        Func<Backend.Data.ApplicationDbContext, IQueryable<T>> set) where T : class, IHasPublicId
    {
        if (!EntityRef.TryParse(raw, out var reference)) return null;
        if (reference.Id is { } id) return id;
        var db = (Backend.Data.ApplicationDbContext)http.RequestServices.GetService(typeof(Backend.Data.ApplicationDbContext))!;
        return await set(db).IgnoreQueryFilters().ResolveIdAsync(reference);
    }
}

public static class EntityRefQueryExtensions
{
    /// <summary>
    /// Filtre sur l'identifiant entier ou public selon la forme reçue ; une seule comparaison, traduite en SQL
    /// sur la clé primaire ou sur l'index unique de PublicId.
    /// </summary>
    public static IQueryable<T> WhereRef<T>(this IQueryable<T> query, EntityRef reference) where T : class, IHasPublicId
    {
        if (reference.PublicId is { } publicId)
            return query.Where(e => e.PublicId == publicId);
        if (reference.Id is { } id)
            return query.Where(e => e.Id == id);
        return query.Where(_ => false);
    }

    /// <summary>
    /// Identifiant entier de l'entité référencée, pour garder le reste d'une action inchangé : l'ancienne forme est
    /// rendue telle quelle (aucune requête, comportement identique à {id:int}) ; un uuid est cherché (filtres de
    /// requête compris, donc null pour une entité supprimée) ; null si introuvable.
    /// </summary>
    public static async Task<int?> ResolveIdAsync<T>(this IQueryable<T> query, EntityRef reference, CancellationToken ct = default)
        where T : class, IHasPublicId
    {
        if (reference.Id is { } id) return id;
        if (reference.PublicId is not { } publicId) return null;
        return await query.Where(e => e.PublicId == publicId).Select(e => (int?)e.Id).FirstOrDefaultAsync(ct);
    }
}
