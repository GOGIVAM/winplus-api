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
}
