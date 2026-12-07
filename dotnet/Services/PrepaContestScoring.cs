namespace Backend.Services;

/// <summary>
/// Calcul d'un concours blanc de prépa (lot 3 étape 10), sans base de données : note sur 20 de chaque épreuve,
/// moyenne pondérée par les coefficients, rang (ex æquo au même rang) et admissibilité simulée.
///
/// Règles, celles d'un concours :
///  * note d'une épreuve : la note saisie (ramenée du barème sur 20) prime ; sinon la copie en ligne (pourcentage / 5) ;
///  * absent à une épreuve = éliminé (non classé, non admissible) ;
///  * épreuve sans note ni absence = copie attendue : le candidat n'est pas encore classé (moyenne partielle affichée) ;
///  * admissible = classé, moyenne ≥ seuil, aucune note sous la note éliminatoire, rang ≤ nombre de places.
/// </summary>
public static class PrepaContestScoring
{
    public sealed record Paper(int Id, string Subject, decimal Coefficient, decimal MaxMark);

    /// <summary>Note saisie : <paramref name="Mark"/> sur le barème de l'épreuve, ou absence.</summary>
    public sealed record Entered(decimal? Mark, bool Absent);

    public sealed record Rules(int? AdmitCount, decimal? PassMark, decimal? EliminatoryMark);

    /// <summary>Note d'un candidat à une épreuve : sur 20, absent, ou attendue (les deux faux, Mark null).</summary>
    public sealed record PaperResult(int PaperId, decimal? Mark, bool Absent, string Source);

    /// <summary>
    /// Statut : ranked (classé), absent (éliminé pour absence), pending (copie attendue).
    /// </summary>
    public sealed record Row(int StudentId, IReadOnlyList<PaperResult> Papers, decimal? Average, decimal? PartialAverage,
        int? Rank, string Status, bool Admissible, bool Eliminated);

    public sealed record Result(IReadOnlyList<Row> Rows, int Admissible, decimal? AdmissionBar);

    public static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    /// <param name="entered">Notes saisies, par (épreuve, candidat).</param>
    /// <param name="online">Copies en ligne en pourcentage, par (épreuve, candidat).</param>
    public static Result Compute(IReadOnlyList<Paper> papers, IReadOnlyList<int> students,
        IReadOnlyDictionary<(int Paper, int Student), Entered> entered,
        IReadOnlyDictionary<(int Paper, int Student), double> online, Rules rules)
    {
        var rows = new List<Row>();
        foreach (var s in students)
        {
            var results = papers.Select(p =>
            {
                if (entered.TryGetValue((p.Id, s), out var e))
                {
                    if (e.Absent) return new PaperResult(p.Id, null, true, "entered");
                    if (e.Mark is { } m && p.MaxMark > 0) return new PaperResult(p.Id, Round(m / p.MaxMark * 20m), false, "entered");
                }
                if (online.TryGetValue((p.Id, s), out var pct))
                    return new PaperResult(p.Id, Round((decimal)pct / 5m), false, "online");
                return new PaperResult(p.Id, null, false, "pending");
            }).ToList();

            var noted = results.Where(r => r.Mark != null).ToList();
            decimal? Weighted(IEnumerable<PaperResult> rs)
            {
                var list = rs.ToList();
                var coef = list.Sum(r => papers.First(p => p.Id == r.PaperId).Coefficient);
                return coef <= 0 ? null : Round(list.Sum(r => r.Mark!.Value * papers.First(p => p.Id == r.PaperId).Coefficient) / coef);
            }

            var absent = results.Any(r => r.Absent);
            var complete = papers.Count > 0 && noted.Count == papers.Count;
            var status = absent ? "absent" : complete ? "ranked" : "pending";
            var eliminated = absent || (rules.EliminatoryMark is { } elim && noted.Any(r => r.Mark < elim));
            rows.Add(new Row(s, results, complete ? Weighted(noted) : null, noted.Count == 0 ? null : Weighted(noted),
                null, status, false, eliminated));
        }

        // Rang des classés, ex æquo au même rang ; puis admissibilité.
        var ranked = rows.Where(r => r.Status == "ranked").OrderByDescending(r => r.Average).ToList();
        var final = new List<Row>();
        foreach (var r in ranked)
        {
            var rank = ranked.FindIndex(o => o.Average == r.Average) + 1;
            var admissible = !r.Eliminated && (rules.PassMark is not { } pass || r.Average >= pass);
            final.Add(r with { Rank = rank, Admissible = admissible });
        }
        // Places : les N premiers admissibles dans l'ordre du classement (un éliminé bien classé ne prend pas de
        // place) ; un ex æquo du dernier admis est admis aussi.
        if (rules.AdmitCount is { } n)
        {
            var kept = 0;
            decimal? lastAverage = null;
            for (var i = 0; i < final.Count; i++)
            {
                var r = final[i];
                if (!r.Admissible) continue;
                var admissible = kept < n || r.Average == lastAverage;
                if (admissible) { kept++; lastAverage = r.Average; }
                final[i] = r with { Admissible = admissible };
            }
        }
        final.AddRange(rows.Where(r => r.Status != "ranked").OrderBy(r => r.Status).ThenByDescending(r => r.PartialAverage ?? -1));

        var admitted = final.Where(r => r.Admissible).ToList();
        return new Result(final, admitted.Count, admitted.Count == 0 ? null : admitted.Min(r => r.Average));
    }
}
