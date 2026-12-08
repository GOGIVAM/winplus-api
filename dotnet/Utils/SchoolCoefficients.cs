namespace Backend.Utils;

/// <summary>
/// Coefficients officiels par défaut, par série (lot 4 étape 13b). Servent à PRÉ-REMPLIR les coefficients d'une
/// classe (table SubjectCoefficients) ; l'établissement les ajuste ensuite (Source passe à « custom »).
/// <para>
/// Ce sont des valeurs de départ raisonnables, volontairement éditables : elles ne prétendent pas remplacer la
/// grille officielle exacte d'un examen. Un établissement part de là et corrige. Les libellés de matières suivent
/// les noms usuels ; la matière reste choisie dans un sélecteur côté client.
/// </para>
/// </summary>
public static class SchoolCoefficients
{
    public record SubjectCoefficientDefault(string Subject, decimal Coefficient);

    // Tronc commun / premier cycle (aucune série précisée).
    private static readonly SubjectCoefficientDefault[] General =
    {
        new("Mathématiques", 4), new("Français", 4), new("Anglais", 4),
        new("Sciences physiques", 2), new("SVT", 2), new("Histoire-Géographie", 2),
        new("Éducation civique", 1), new("Informatique", 1), new("EPS", 1),
    };

    private static readonly SubjectCoefficientDefault[] SerieC =
    {
        new("Mathématiques", 6), new("Physique", 5), new("SVT", 4), new("Français", 3),
        new("Philosophie", 3), new("Anglais", 2), new("Histoire-Géographie", 2),
        new("Informatique", 2), new("EPS", 1),
    };

    private static readonly SubjectCoefficientDefault[] SerieD =
    {
        new("SVT", 6), new("Physique", 5), new("Mathématiques", 4), new("Français", 3),
        new("Philosophie", 3), new("Anglais", 2), new("Histoire-Géographie", 2),
        new("Informatique", 2), new("EPS", 1),
    };

    private static readonly SubjectCoefficientDefault[] SerieA =
    {
        new("Français", 5), new("Philosophie", 4), new("Anglais", 4), new("Histoire-Géographie", 4),
        new("Langues vivantes", 3), new("Mathématiques", 2), new("Éducation civique", 1), new("EPS", 1),
    };

    private static readonly SubjectCoefficientDefault[] SerieTi =
    {
        new("Mathématiques", 5), new("Informatique", 5), new("Physique", 4), new("Français", 3),
        new("Philosophie", 3), new("Anglais", 2), new("Histoire-Géographie", 2), new("EPS", 1),
    };

    /// <summary>Modèle de coefficients par défaut pour une série (A, C, D, TI…). Série inconnue ou nulle → tronc commun.</summary>
    public static IReadOnlyList<SubjectCoefficientDefault> DefaultFor(string? series)
    {
        var s = (series ?? string.Empty).Trim().ToUpperInvariant();
        return s switch
        {
            "C" => SerieC,
            "D" => SerieD,
            "A" or "A4" => SerieA,
            "TI" or "F" or "E" => SerieTi,
            _ => General,
        };
    }

    /// <summary>Séries pour lesquelles un modèle dédié existe (sinon tronc commun).</summary>
    public static readonly string[] KnownSeries = { "A", "C", "D", "TI" };
}
