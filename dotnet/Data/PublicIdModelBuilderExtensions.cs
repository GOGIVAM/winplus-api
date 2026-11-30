using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Data;

public static class PublicIdModelBuilderExtensions
{
    /// <summary>
    /// Identifiant public d'une entité migrée (plan UUID, voir <see cref="IHasPublicId"/>) : index unique, et valeur
    /// par défaut côté base pour les lignes insérées hors de l'application (scripts SQL). La valeur normale est
    /// produite par l'application (initialiseur de la propriété).
    /// </summary>
    public static EntityTypeBuilder<T> HasPublicId<T>(this EntityTypeBuilder<T> builder) where T : class, IHasPublicId
    {
        builder.Property(e => e.PublicId).HasDefaultValueSql("gen_random_uuid()");
        builder.HasIndex(e => e.PublicId).IsUnique();
        return builder;
    }
}
