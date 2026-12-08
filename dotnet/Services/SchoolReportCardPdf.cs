using System.Globalization;
using Backend.Utils;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Backend.Services;

/// <summary>
/// Bulletin officiel PDF du mode École (08/12/2026, lot 4 étape 13e) : une page A4 par élève, à l'en-tête de
/// l'établissement. Tableau des matières (coefficient, notes des colonnes de la période, moyenne, points, rang,
/// appréciation), totaux, moyenne générale, rang, statistiques de la classe, absences et distinction, cadres de
/// signature. Français ou anglais (?lang=en). À l'identité WinPlus (<see cref="WinPlusPdfBrand"/> : encre, turquoise,
/// bleu, crème, police Archivo, logo et slogan).
/// </summary>
public static class SchoolReportCardPdf
{
    private const string Ink = WinPlusPdfBrand.Ink;
    private const string Accent = WinPlusPdfBrand.Turquoise;
    private const string Blue = WinPlusPdfBrand.Blue;
    private const string Soft = WinPlusPdfBrand.Cream;
    private const string Muted = WinPlusPdfBrand.Muted;

    private sealed record Labels(
        string Title, string Year, string Student, string Matricule, string Class, string Enrolled,
        string Subject, string Coef, string Average, string Points, string Rank, string Appreciation, string Total,
        string General, string ClassRank, string ClassAverage, string Highest, string Lowest, string PassRate,
        string Absences, string Justified, string Unjustified, string Distinction, string Annual,
        string Teacher, string Head, string Parents, string Generated, string Unranked, string Tie,
        IReadOnlyDictionary<string, string> Appreciations, IReadOnlyDictionary<string, string> Distinctions);

    private static readonly Labels Fr = new(
        "BULLETIN DE NOTES", "Année scolaire", "Élève", "Matricule", "Classe", "Effectif",
        "Matière", "Coef.", "Moy./20", "Points", "Rang", "Appréciation", "Total",
        "Moyenne générale", "Rang", "Moyenne de la classe", "Plus forte moyenne", "Plus faible moyenne", "Taux de réussite",
        "Absences", "justifiées", "non justifiées", "Distinction", "Bilan annuel",
        "Le professeur principal", "Le chef d'établissement", "Les parents", "Édité le {0}", "non classé", "ex",
        new Dictionary<string, string>
        {
            ["excellent"] = "Excellent", ["very_good"] = "Très bien", ["good"] = "Bien", ["fairly_good"] = "Assez bien",
            ["fair"] = "Passable", ["insufficient"] = "Insuffisant", ["weak"] = "Faible", ["very_weak"] = "Très faible",
        },
        new Dictionary<string, string>
        {
            ["congratulations"] = "Tableau d'honneur, félicitations", ["encouragements"] = "Tableau d'honneur, encouragements",
            ["honour_roll"] = "Tableau d'honneur", ["warning"] = "Avertissement",
        });

    private static readonly Labels En = new(
        "REPORT CARD", "School year", "Student", "Registration no.", "Class", "Class size",
        "Subject", "Coef.", "Avg./20", "Points", "Rank", "Remark", "Total",
        "Overall average", "Rank", "Class average", "Highest average", "Lowest average", "Pass rate",
        "Absences", "excused", "unexcused", "Distinction", "Annual report",
        "Class teacher", "Principal", "Parents", "Issued on {0}", "unranked", "tie",
        new Dictionary<string, string>
        {
            ["excellent"] = "Excellent", ["very_good"] = "Very good", ["good"] = "Good", ["fairly_good"] = "Fairly good",
            ["fair"] = "Fair", ["insufficient"] = "Insufficient", ["weak"] = "Weak", ["very_weak"] = "Very weak",
        },
        new Dictionary<string, string>
        {
            ["congratulations"] = "Honour roll, congratulations", ["encouragements"] = "Honour roll, encouragement",
            ["honour_roll"] = "Honour roll", ["warning"] = "Warning",
        });

    private static string N(decimal? v) => v.HasValue ? v.Value.ToString("0.00", CultureInfo.InvariantCulture) : "-";

    private static string C(decimal v) => v.ToString(v == Math.Floor(v) ? "0" : "0.0", CultureInfo.InvariantCulture);

    private static string RankText(int? rank, bool tie, Labels l, bool english)
    {
        if (rank is not int r) return "-";
        var ordinal = english
            ? r + (r % 100 is 11 or 12 or 13 ? "th" : (r % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" })
            : r == 1 ? "1er" : r + "e";
        return tie ? $"{ordinal} {l.Tie}" : ordinal;
    }

    /// <summary>Rend les bulletins des élèves <paramref name="studentIds"/> (tous les élèves si null), une page chacun.</summary>
    public static byte[] Render(SchoolReportCards.Report report, IReadOnlyCollection<int>? studentIds, string? lang)
    {
        var english = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);
        var l = english ? En : Fr;
        WinPlusPdfBrand.EnsureFonts();
        var logo = WinPlusPdfBrand.Logo;
        var slogan = english ? WinPlusPdfBrand.SloganEn : WinPlusPdfBrand.Slogan;
        var sep = english ? ": " : " : "; // typographie : espace avant les deux-points en français seulement
        var students = report.Results.Students
            .Where(s => studentIds == null || studentIds.Contains(s.StudentId))
            .OrderBy(s => report.Students.First(x => x.Id == s.StudentId).Name)
            .ToList();
        var periodName = report.PeriodKind == "annual" ? l.Annual : report.PeriodName;
        var issued = string.Format(l.Generated, DateTime.UtcNow.ToString(english ? "MM/dd/yyyy" : "dd/MM/yyyy", CultureInfo.InvariantCulture));
        var stats = report.Results.Class;

        return Document.Create(doc =>
        {
            foreach (var s in students)
            {
                var info = report.Students.First(x => x.Id == s.StudentId);
                doc.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(1.4f, Unit.Centimetre);
                    page.DefaultTextStyle(x => x.FontFamily(WinPlusPdfBrand.FontFamily, Fonts.Arial).FontSize(9).FontColor(Ink));

                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            if (logo != null) row.ConstantItem(40).Height(34).Image(logo).FitArea();
                            if (logo != null) row.ConstantItem(8);
                            row.RelativeItem().AlignMiddle().Column(c =>
                            {
                                c.Item().Text(report.InstitutionName).Bold().FontSize(14).FontColor(Ink);
                                var place = string.Join(" · ", new[] { report.InstitutionCity, report.InstitutionPhone }.Where(x => !string.IsNullOrWhiteSpace(x)));
                                if (place.Length > 0) c.Item().Text(place).FontSize(8).FontColor(Muted);
                            });
                            row.ConstantItem(200).AlignRight().Column(c =>
                            {
                                c.Item().AlignRight().Text(l.Title).Bold().FontSize(13).FontColor(Ink);
                                c.Item().AlignRight().Text(periodName).SemiBold().FontSize(10).FontColor(Blue);
                                c.Item().AlignRight().Text($"{l.Year} {report.Year}").FontSize(8).FontColor(Muted);
                            });
                        });
                        col.Item().PaddingTop(5).LineHorizontal(1.5f).LineColor(Accent);
                    });

                    page.Content().PaddingTop(8).Column(col =>
                    {
                        col.Spacing(8);
                        col.Item().Background(Soft).Padding(7).Row(row =>
                        {
                            row.RelativeItem(3).Text(t => { t.Span($"{l.Student}{sep}").FontColor(Muted); t.Span(info.Name).Bold(); });
                            row.RelativeItem(2).Text(t => { t.Span($"{l.Matricule}{sep}").FontColor(Muted); t.Span(info.Matricule ?? "-"); });
                            row.RelativeItem(2).Text(t => { t.Span($"{l.Class}{sep}").FontColor(Muted); t.Span(report.GroupName).SemiBold(); });
                            row.RelativeItem(1).Text(t => { t.Span($"{l.Enrolled}{sep}").FontColor(Muted); t.Span(stats.Students.ToString(CultureInfo.InvariantCulture)); });
                        });

                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(cd =>
                            {
                                cd.RelativeColumn(3.2f);
                                cd.ConstantColumn(34);
                                foreach (var _ in report.Columns) cd.ConstantColumn(56);
                                cd.ConstantColumn(44);
                                cd.ConstantColumn(44);
                                cd.ConstantColumn(40);
                                cd.RelativeColumn(1.8f);
                            });
                            void Head(string text, bool right = false)
                            {
                                var cell = table.Cell().Background(Ink).PaddingVertical(4).PaddingHorizontal(3);
                                (right ? cell.AlignCenter() : cell).Text(text).Bold().FontSize(8).FontColor(Colors.White);
                            }
                            table.Header(_ =>
                            {
                                Head(l.Subject);
                                Head(l.Coef, true);
                                foreach (var h in report.Columns) Head(h, true);
                                Head(l.Average, true);
                                Head(l.Points, true);
                                Head(l.Rank, true);
                                Head(l.Appreciation);
                            });
                            var i = 0;
                            foreach (var line in s.Subjects)
                            {
                                string bg = i++ % 2 == 0 ? "#FFFFFF" : Soft;
                                void Cell(string text, bool center = true, bool bold = false)
                                {
                                    var c = table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).PaddingVertical(3).PaddingHorizontal(3);
                                    var t = (center ? c.AlignCenter() : c).Text(text);
                                    if (bold) t.Bold();
                                }
                                Cell(line.Subject, center: false);
                                Cell(C(line.Coefficient));
                                foreach (var v in line.SequenceScores) Cell(N(v));
                                Cell(N(line.Average), bold: true);
                                Cell(N(line.Points));
                                Cell(RankText(line.Rank, line.ExAequo, l, english));
                                Cell(line.Appreciation != null && l.Appreciations.TryGetValue(line.Appreciation, out var a) ? a : "-", center: false);
                            }
                            // Totaux
                            void Tot(string text, bool center = true)
                            {
                                var c = table.Cell().Background(Soft).BorderTop(1).BorderColor(Accent).PaddingVertical(4).PaddingHorizontal(3);
                                (center ? c.AlignCenter() : c).Text(text).Bold();
                            }
                            Tot(l.Total, center: false);
                            Tot(C(s.TotalCoefficients));
                            foreach (var _ in report.Columns) Tot("");
                            Tot(N(s.Average));
                            Tot(N(s.TotalPoints));
                            Tot("");
                            Tot("");
                        });

                        col.Item().Row(row =>
                        {
                            row.Spacing(10);
                            row.RelativeItem().Border(1).BorderColor(Accent).Padding(8).Column(c =>
                            {
                                c.Spacing(3);
                                c.Item().Text(t => { t.Span($"{l.General}{sep}").FontColor(Muted); t.Span($"{N(s.Average)} / 20").Bold().FontSize(12).FontColor(Blue); });
                                c.Item().Text(t =>
                                {
                                    t.Span($"{l.ClassRank}{sep}").FontColor(Muted);
                                    t.Span(s.Rank is int ? $"{RankText(s.Rank, s.ExAequo, l, english)} / {stats.Ranked}" : l.Unranked).Bold();
                                });
                                c.Item().Text(t =>
                                {
                                    t.Span($"{l.Appreciation}{sep}").FontColor(Muted);
                                    t.Span(s.Appreciation != null && l.Appreciations.TryGetValue(s.Appreciation, out var a) ? a : "-").SemiBold();
                                });
                                if (s.Distinction != null && l.Distinctions.TryGetValue(s.Distinction, out var d))
                                    c.Item().Text(t => { t.Span($"{l.Distinction}{sep}").FontColor(Muted); t.Span(d).Bold(); });
                                if (report.AbsencesByStudent != null && report.AbsencesByStudent.TryGetValue(s.StudentId, out var abs))
                                    c.Item().Text(t =>
                                    {
                                        t.Span($"{l.Absences}{sep}").FontColor(Muted);
                                        t.Span($"{abs.Total} ({abs.Justified} {l.Justified}, {abs.Unjustified} {l.Unjustified})");
                                    });
                            });
                            row.RelativeItem().Background(Soft).Padding(8).Column(c =>
                            {
                                c.Spacing(3);
                                c.Item().Text(t => { t.Span($"{l.ClassAverage}{sep}").FontColor(Muted); t.Span(N(stats.ClassAverage)).SemiBold(); });
                                c.Item().Text(t => { t.Span($"{l.Highest}{sep}").FontColor(Muted); t.Span(N(stats.Highest)); });
                                c.Item().Text(t => { t.Span($"{l.Lowest}{sep}").FontColor(Muted); t.Span(N(stats.Lowest)); });
                                c.Item().Text(t => { t.Span($"{l.PassRate}{sep}").FontColor(Muted); t.Span(stats.PassRate.HasValue ? $"{N(stats.PassRate)} %" : "-"); });
                            });
                        });

                        col.Item().PaddingTop(10).Row(row =>
                        {
                            row.Spacing(10);
                            foreach (var who in new[] { l.Teacher, l.Head, l.Parents })
                                row.RelativeItem().Height(70).Border(0.5f).BorderColor(Colors.Grey.Lighten1).Padding(5)
                                    .Text(who).FontSize(8).FontColor(Muted);
                        });
                    });

                    page.Footer().Column(f =>
                    {
                        f.Item().LineHorizontal(0.75f).LineColor(Accent);
                        f.Item().PaddingTop(3).Row(r =>
                        {
                            r.RelativeItem().Text(issued).FontSize(7).FontColor(Muted);
                            r.RelativeItem().AlignRight().Text(t =>
                            {
                                t.Span("WinPlus · ").Bold().FontSize(7).FontColor(Ink);
                                t.Span(slogan).Italic().FontSize(7).FontColor(Accent);
                            });
                        });
                    });
                });
            }
        }).GeneratePdf();
    }
}
