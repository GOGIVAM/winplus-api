namespace Backend.Utils;

/// <summary>
/// Les trois modes d'un établissement WinPlus (03/12/2026) : un « établissement » peut être une école
/// (classes, année scolaire, bulletins), une prépa (sessions tournées vers un examen ou un concours) ou un
/// groupe de tutorat (petits groupes suivis par un tuteur, cotisation des parents). Le mode règle le
/// vocabulaire, les menus et le guide de démarrage côté site et mobile ; le type précise l'établissement
/// à l'intérieur de son mode.
/// </summary>
public static class InstitutionModes
{
    public const string Ecole = "ecole";
    public const string Prepa = "prepa";
    public const string Tutorat = "tutorat";

    public static readonly string[] All = { Ecole, Prepa, Tutorat };

    /// <summary>Types acceptés, par mode. Les types antérieurs au 03/12 sont tous rangés sous un mode.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> TypesByMode = new Dictionary<string, string[]>
    {
        [Ecole] = new[] { "ecole_primaire", "college", "lycee", "lycee_technique", "universite", "grande_ecole", "centre_formation" },
        [Prepa] = new[] { "centre_concours" },
        [Tutorat] = new[] { "groupe_tutorat" },
    };

    public static readonly string[] AllTypes = TypesByMode.Values.SelectMany(t => t).ToArray();

    public static bool IsMode(string? mode) => mode != null && All.Contains(mode);

    public static bool IsType(string? type) => type != null && AllTypes.Contains(type);

    /// <summary>Mode d'un type connu ; école par défaut (types anciens comme « school » ou vides).</summary>
    public static string ModeOfType(string? type)
    {
        foreach (var (mode, types) in TypesByMode)
            if (type != null && types.Contains(type)) return mode;
        return Ecole;
    }

    /// <summary>Mode effectif d'un établissement : le mode enregistré, sinon celui déduit du type.</summary>
    public static string Effective(string? mode, string? type) => IsMode(mode) ? mode! : ModeOfType(type);

    /// <summary>
    /// Les dix régions du Cameroun (03/12/2026, étape 1.4) : la région de la fiche est choisie dans cette liste
    /// (avant : texte libre, ce qui faussait la comparaison régionale, groupée par région).
    /// </summary>
    public static readonly string[] Regions =
    {
        "Adamaoua", "Centre", "Est", "Extrême-Nord", "Littoral", "Nord", "Nord-Ouest", "Ouest", "Sud", "Sud-Ouest",
    };

    /// <summary>Région canonique pour une saisie (casse, accents, espaces et tirets ignorés) ; null si inconnue.</summary>
    public static string? CanonicalRegion(string? raw)
    {
        static string Key(string v) => new string(v.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => char.IsLetter(c) && System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Select(char.ToLowerInvariant).ToArray());
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var k = Key(raw);
        return Regions.FirstOrDefault(r => Key(r) == k);
    }
}
