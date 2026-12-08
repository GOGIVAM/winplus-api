namespace Backend.Utils;

/// <summary>
/// Moyennes et rangs du mode École (08/12/2026, lot 4 étapes 13c et 13d). Calcul pur, sans base de données, à
/// partir des notes sur 20 et des coefficients de la classe ; rien n'est stocké (les notes restent la seule source).
/// <list type="bullet">
/// <item>Séquence : la note de la matière est la moyenne de la matière.</item>
/// <item>Trimestre : moyenne de la matière = moyenne des notes saisies de ses séquences (une séquence sans note est ignorée).</item>
/// <item>Année : moyenne de la matière = moyenne de ses moyennes trimestrielles disponibles.</item>
/// <item>Moyenne générale = somme (moyenne × coefficient) / somme des coefficients des matières qui ont une moyenne.</item>
/// <item>Rang : classement « olympique » (ex æquo au même rang, le suivant saute : 1, 2, 2, 4) ; sans moyenne = non classé.</item>
/// </list>
/// Les moyennes sont arrondies au centième, à la manière d'un bulletin.
/// </summary>
public static class SchoolReportCalculator
{
    public record Subject(string Name, decimal Coefficient);

    /// <summary>Note d'un élève pour une matière et une séquence (Score NULL = non saisie).</summary>
    public record Grade(int StudentId, string Subject, int SequenceId, decimal? Score);

    /// <summary>Séquence et trimestre auquel elle appartient (null si aucun).</summary>
    public record Sequence(int Id, int? TermId);

    public record SubjectResult(string Subject, decimal Coefficient, decimal? Average, decimal? Points, int? Rank,
        bool ExAequo, IReadOnlyList<decimal?> SequenceScores, string? Appreciation);

    public record StudentResult(int StudentId, decimal? Average, decimal TotalCoefficients, decimal TotalPoints,
        int? Rank, bool ExAequo, IReadOnlyList<SubjectResult> Subjects, string? Appreciation, string? Distinction);

    public record SubjectStats(string Subject, decimal Coefficient, decimal? ClassAverage, decimal? Highest,
        decimal? Lowest, int Graded, int Passed);

    public record ClassStats(int Students, int Ranked, decimal? ClassAverage, decimal? Highest, decimal? Lowest,
        int Passed, decimal? PassRate);

    public record Results(IReadOnlyList<StudentResult> Students, IReadOnlyList<SubjectStats> Subjects, ClassStats Class);

    /// <summary>Seuil de réussite (moyenne sur 20).</summary>
    public const decimal PassMark = 10m;

    private static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    private static decimal? Mean(IEnumerable<decimal?> values)
    {
        var list = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return list.Count == 0 ? null : list.Average();
    }

    /// <summary>
    /// Appréciation d'une moyenne sur 20 (code stable, traduit par les écrans et le PDF) :
    /// excellent ≥ 18, very_good ≥ 16, good ≥ 14, fairly_good ≥ 12, fair ≥ 10, insufficient ≥ 8, weak ≥ 5, very_weak.
    /// </summary>
    public static string? AppreciationFor(decimal? average) => average switch
    {
        null => null,
        >= 18m => "excellent",
        >= 16m => "very_good",
        >= 14m => "good",
        >= 12m => "fairly_good",
        >= 10m => "fair",
        >= 8m => "insufficient",
        >= 5m => "weak",
        _ => "very_weak",
    };

    /// <summary>
    /// Distinction usuelle d'une moyenne générale : congratulations (félicitations) ≥ 16, encouragements ≥ 14,
    /// honour_roll (tableau d'honneur) ≥ 12, warning (avertissement) &lt; 8 ; null entre les deux ou sans moyenne.
    /// </summary>
    public static string? DistinctionFor(decimal? average) => average switch
    {
        null => null,
        >= 16m => "congratulations",
        >= 14m => "encouragements",
        >= 12m => "honour_roll",
        < 8m => "warning",
        _ => null,
    };

    /// <summary>Rangs olympiques d'une liste (clé, valeur) : valeur décroissante, égalités au même rang, sans valeur = null.</summary>
    public static Dictionary<int, (int? Rank, bool ExAequo)> Ranks(IEnumerable<(int Key, decimal? Value)> values)
    {
        var all = values.ToList();
        var result = all.ToDictionary(v => v.Key, _ => ((int?)null, false));
        var ordered = all.Where(v => v.Value.HasValue).OrderByDescending(v => v.Value!.Value).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var value = ordered[i].Value!.Value;
            var rank = ordered.FindIndex(o => o.Value!.Value == value) + 1;
            var tied = ordered.Count(o => o.Value!.Value == value) > 1;
            result[ordered[i].Key] = (rank, tied);
        }
        return result;
    }

    /// <summary>
    /// Calcule les résultats d'une classe.
    /// <paramref name="columns"/> : les colonnes du bulletin, dans l'ordre. Pour une séquence, une seule colonne
    /// (la séquence) ; pour un trimestre, ses séquences ; pour l'année, les trimestres (chacun = ses séquences).
    /// La moyenne d'une matière = moyenne des colonnes disponibles, chaque colonne valant la moyenne de ses séquences.
    /// </summary>
    public static Results Compute(IReadOnlyList<Subject> subjects, IReadOnlyList<int> studentIds,
        IReadOnlyList<IReadOnlyList<int>> columns, IReadOnlyList<Grade> grades)
    {
        var scores = grades
            .Where(g => g.Score.HasValue)
            .GroupBy(g => (g.StudentId, g.Subject, g.SequenceId))
            .ToDictionary(g => g.Key, g => g.Last().Score);

        var perStudent = new List<(int StudentId, List<(Subject Subject, decimal? Average, List<decimal?> Cols)> Lines)>();
        foreach (var sid in studentIds)
        {
            var lines = new List<(Subject, decimal?, List<decimal?>)>();
            foreach (var subject in subjects)
            {
                var cols = columns.Select(seqs =>
                {
                    var m = Mean(seqs.Select(s => scores.TryGetValue((sid, subject.Name, s), out var v) ? v : null));
                    return m.HasValue ? Round(m.Value) : (decimal?)null;
                }).ToList();
                var avg = Mean(cols);
                lines.Add((subject, avg.HasValue ? Round(avg.Value) : null, cols));
            }
            perStudent.Add((sid, lines));
        }

        // Rangs par matière.
        var subjectRanks = subjects.ToDictionary(s => s.Name, s => Ranks(perStudent.Select(p =>
            (p.StudentId, p.Lines.First(l => l.Subject.Name == s.Name).Average))));

        var students = perStudent.Select(p =>
        {
            var graded = p.Lines.Where(l => l.Average.HasValue).ToList();
            var totalCoef = graded.Sum(l => l.Subject.Coefficient);
            var totalPoints = Round(graded.Sum(l => l.Average!.Value * l.Subject.Coefficient));
            decimal? average = totalCoef > 0 ? Round(graded.Sum(l => l.Average!.Value * l.Subject.Coefficient) / totalCoef) : null;
            var subjectsOut = p.Lines.Select(l =>
            {
                var (rank, tie) = subjectRanks[l.Subject.Name][p.StudentId];
                return new SubjectResult(l.Subject.Name, l.Subject.Coefficient, l.Average,
                    l.Average.HasValue ? Round(l.Average.Value * l.Subject.Coefficient) : null, rank, tie, l.Cols,
                    AppreciationFor(l.Average));
            }).ToList();
            return (p.StudentId, average, totalCoef, totalPoints, subjectsOut);
        }).ToList();

        var generalRanks = Ranks(students.Select(s => (s.StudentId, s.average)));
        var studentResults = students.Select(s =>
        {
            var (rank, tie) = generalRanks[s.StudentId];
            return new StudentResult(s.StudentId, s.average, s.totalCoef, s.totalPoints, rank, tie, s.subjectsOut,
                AppreciationFor(s.average), DistinctionFor(s.average));
        }).ToList();

        var subjectStats = subjects.Select(subject =>
        {
            var avgs = studentResults.Select(s => s.Subjects.First(x => x.Subject == subject.Name).Average)
                .Where(a => a.HasValue).Select(a => a!.Value).ToList();
            return new SubjectStats(subject.Name, subject.Coefficient,
                avgs.Count == 0 ? null : Round(avgs.Average()),
                avgs.Count == 0 ? null : avgs.Max(), avgs.Count == 0 ? null : avgs.Min(),
                avgs.Count, avgs.Count(a => a >= PassMark));
        }).ToList();

        var generals = studentResults.Where(s => s.Average.HasValue).Select(s => s.Average!.Value).ToList();
        var passed = generals.Count(a => a >= PassMark);
        var classStats = new ClassStats(studentIds.Count, generals.Count,
            generals.Count == 0 ? null : Round(generals.Average()),
            generals.Count == 0 ? null : generals.Max(), generals.Count == 0 ? null : generals.Min(),
            passed, generals.Count == 0 ? null : Round(100m * passed / generals.Count));

        return new Results(studentResults, subjectStats, classStats);
    }
}
