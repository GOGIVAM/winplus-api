namespace Backend.Utils;

/// <summary>
/// Examens qu'une session de prépa peut viser (lot 3, étape 9). Mêmes codes que le Coach d'examen du site
/// (pages/ExamCoach) quand ils existent, pour qu'un candidat ouvre le Coach réglé sur l'examen de sa session ;
/// GCE O/A et Probatoire ajoutés. « CONCOURS » se précise par un concours du calendrier (ConcoursEvent).
/// Le libellé affiché est traduit par les clients (clé = code) ; <see cref="Libelle"/> sert de repli au serveur.
/// </summary>
public static class PrepaExams
{
    public static readonly IReadOnlyDictionary<string, string> Codes = new Dictionary<string, string>
    {
        ["CEPD"] = "CEP / CEPD",
        ["BEPC"] = "BEPC",
        ["GCE_O"] = "GCE O Level",
        ["PROBATOIRE"] = "Probatoire",
        ["BAC_A"] = "Baccalauréat A",
        ["BAC_C"] = "Baccalauréat C",
        ["BAC_D"] = "Baccalauréat D",
        ["BAC_TI"] = "Baccalauréat TI",
        ["BAC_G"] = "Baccalauréat technique (G)",
        ["GCE_A"] = "GCE A Level",
        ["ENSP"] = "Concours ENSP",
        ["ENSPT"] = "Concours ENSPT",
        ["CONCOURS"] = "Concours",
    };

    /// <summary>Code connu (casse ignorée), rendu sous sa forme canonique ; null sinon.</summary>
    public static string? Normaliser(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var c = code.Trim().ToUpperInvariant();
        return Codes.ContainsKey(c) ? c : null;
    }

    public static string Libelle(string code) => Codes.TryGetValue(code, out var l) ? l : code;

    /// <summary>Jours restants avant l'examen (0 le jour même, négatif une fois passé), à la date du jour UTC.</summary>
    public static int? JoursRestants(DateTime? examDate, DateTime? aujourdhui = null)
    {
        if (examDate is not { } d) return null;
        var jour = (aujourdhui ?? DateTime.UtcNow).Date;
        return (int)(d.Date - jour).TotalDays;
    }
}
