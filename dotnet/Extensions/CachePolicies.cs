namespace Backend.Extensions;

/// <summary>
/// Règles du cache de sortie (Program.cs, AddOutputCache).
/// <see cref="LecturePublique"/> : lectures publiques très demandées (fiche et liste des épreuves, avis, tarifs, accueil,
/// catégories). Gardées 60 secondes, par adresse complète (filtres, pages, ?lang), par Accept-Language et par Origin (en-têtes CORS). Seules les
/// requêtes anonymes sont servies depuis le cache : la règle par défaut d'ASP.NET ne met jamais en cache une requête
/// qui porte un en-tête Authorization, ni une réponse qui pose un cookie. Un compte connecté voit donc toujours ses
/// données propres (achats, assignations, contenus non publiés pour un admin) ; un visiteur voit une modification de
/// l'admin au plus une minute après.
/// </summary>
public static class CachePolicies
{
    public const string LecturePublique = "lecture-publique";
}
