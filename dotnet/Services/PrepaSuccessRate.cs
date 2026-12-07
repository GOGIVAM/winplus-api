using Backend.Models.Entities;

namespace Backend.Services;

/// <summary>
/// Taux de réussite d'une prépa (lot 3 étape 11), calculé par le serveur à partir des résultats réels saisis.
/// Un taux se calcule par examen et par année : admis / présents (admis + échoués), arrondi à l'unité ; les
/// absents ne comptent pas parmi les présents mais restent indiqués. Il n'est publiable qu'à partir de
/// <see cref="MinPresented"/> présents, pour éviter un « 100 % » sur deux candidats.
/// </summary>
public static class PrepaSuccessRate
{
    public const int MinPresented = 5;

    public sealed record Line(
        string? ExamType, int? ConcoursEventId, string ExamLabel, int Year,
        int Admitted, int Failed, int Absent, int Presented, int? Rate, bool Publishable);

    public static int? Rate(int admitted, int presented) =>
        presented <= 0 ? null : (int)Math.Round(admitted * 100m / presented, MidpointRounding.AwayFromZero);

    /// <summary>Une ligne par examen et par année, de la plus récente à la plus ancienne.</summary>
    public static List<Line> Compute(IEnumerable<PrepaRealResult> results) => results
        .GroupBy(r => (r.ExamType, r.ConcoursEventId, r.Year))
        .Select(g =>
        {
            var admitted = g.Count(r => r.Outcome == PrepaRealResult.Admitted);
            var failed = g.Count(r => r.Outcome == PrepaRealResult.Failed);
            var absent = g.Count(r => r.Outcome == PrepaRealResult.Absent);
            var presented = admitted + failed;
            var label = g.OrderByDescending(r => r.UpdatedAt).First().ExamLabel;
            return new Line(g.Key.ExamType, g.Key.ConcoursEventId, label, g.Key.Year,
                admitted, failed, absent, presented, Rate(admitted, presented), presented >= MinPresented);
        })
        .OrderByDescending(l => l.Year).ThenBy(l => l.ExamLabel, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>
    /// Codes d'examen (Utils/PrepaExams.cs) qui correspondent à une page publique de concours du site
    /// (/concours/{slug}). Les concours du calendrier se rattachent en plus par leur propre slug.
    /// </summary>
    public static IReadOnlyList<string> CodesForSlug(string slug) => (slug ?? "").Trim().ToLowerInvariant() switch
    {
        "bac" => new[] { "BAC_A", "BAC_C", "BAC_D", "BAC_TI", "BAC_G" },
        "bepc" => new[] { "BEPC" },
        "probatoire" => new[] { "PROBATOIRE" },
        "gce-o-level" => new[] { "GCE_O" },
        "gce-a-level" => new[] { "GCE_A" },
        "polytechnique" => new[] { "ENSP" },
        _ => Array.Empty<string>(),
    };
}
