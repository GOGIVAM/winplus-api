namespace Backend.Models.Entities;

/// <summary>
/// Migration des identifiants entiers vers un identifiant public (plan UUID validé par Georges le 30/11/2026).
///
/// Une entité exposée à l'extérieur reçoit un <c>PublicId</c> (uuid) À CÔTÉ de sa clé entière : la clé
/// primaire et toutes les clés étrangères restent des entiers (jamais remplacées). Le <c>PublicId</c> sert
/// uniquement aux échanges avec les clients (URL, réponses JSON) : il ne révèle ni le volume ni l'ordre des
/// enregistrements et ne se devine pas.
///
/// Convention pour une entité migrée (un lot à la fois) :
/// <list type="number">
///   <item>Entité : implémenter cette interface avec
///     <c>public Guid PublicId { get; set; } = Guid.NewGuid();</c> (valeur produite à la création, côté
///     application, donc aussi en base de test en mémoire).</item>
///   <item>Modèle EF : <c>modelBuilder.Entity&lt;X&gt;().HasPublicId();</c> (index unique).</item>
///   <item>Base : <c>SELECT winplus_ensure_public_id('Table');</c> dans le SQL_PublicId_&lt;n&gt;_*.sql du lot
///     (fonction posée par SQL_PublicId_0_Socle.sql).</item>
///   <item>DTO de sortie : ajouter <c>PublicId</c> (sérialisé <c>publicId</c>) en gardant <c>Id</c> pendant la
///     transition ; les liens émis passent à <c>publicId</c>.</item>
///   <item>Routes : <c>{id}</c> au lieu de <c>{id:int}</c>, et <c>EntityRef.TryParse</c> +
///     <c>WhereRef</c> pour accepter l'entier ou l'uuid (double forme) tant que d'anciens clients circulent.</item>
/// </list>
/// </summary>
public interface IHasPublicId
{
    int Id { get; }
    Guid PublicId { get; }
}
