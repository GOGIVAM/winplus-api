using Backend.Utils;
using Xunit;

namespace Backend.Tests
{
    /// <summary>Moyennes, rangs et appréciations du bulletin du mode École (lot 4 étapes 13c/d).</summary>
    public class SchoolReportCalculatorTests
    {
        private static readonly SchoolReportCalculator.Subject[] Subjects =
        {
            new("Mathématiques", 4m), new("Français", 3m), new("Anglais", 2m),
        };

        private static SchoolReportCalculator.Grade G(int s, string sub, int seq, decimal? v) => new(s, sub, seq, v);

        [Fact]
        public void Moyenne_generale_ponderee_par_les_coefficients()
        {
            var grades = new[] { G(1, "Mathématiques", 10, 12m), G(1, "Français", 10, 10m), G(1, "Anglais", 10, 16m) };
            var r = SchoolReportCalculator.Compute(Subjects, new[] { 1 }, new[] { new[] { 10 } }, grades);
            var s = r.Students.Single();
            // (12*4 + 10*3 + 16*2) / 9 = 110 / 9 = 12.22
            Assert.Equal(12.22m, s.Average);
            Assert.Equal(9m, s.TotalCoefficients);
            Assert.Equal(110m, s.TotalPoints);
            Assert.Equal(1, s.Rank);
            Assert.Equal("fairly_good", s.Appreciation);
            Assert.Equal("honour_roll", s.Distinction);
        }

        [Fact]
        public void Trimestre_moyenne_des_sequences_et_sequence_vide_ignoree()
        {
            var grades = new[]
            {
                G(1, "Mathématiques", 1, 10m), G(1, "Mathématiques", 2, 15m),
                G(1, "Français", 1, 8m), G(1, "Français", 2, null),
            };
            var r = SchoolReportCalculator.Compute(Subjects, new[] { 1 }, new[] { new[] { 1 }, new[] { 2 } }, grades);
            var s = r.Students.Single();
            Assert.Equal(12.5m, s.Subjects.First(x => x.Subject == "Mathématiques").Average);
            Assert.Equal(8m, s.Subjects.First(x => x.Subject == "Français").Average);
            Assert.Null(s.Subjects.First(x => x.Subject == "Anglais").Average);
            // Anglais sans note : exclu du total des coefficients. (12.5*4 + 8*3) / 7 = 74 / 7 = 10.57
            Assert.Equal(7m, s.TotalCoefficients);
            Assert.Equal(10.57m, s.Average);
        }

        [Fact]
        public void Bilan_annuel_moyenne_des_trimestres()
        {
            var subjects = new[] { new SchoolReportCalculator.Subject("Mathématiques", 1m) };
            var grades = new[] { G(1, "Mathématiques", 1, 10m), G(1, "Mathématiques", 2, 12m), G(1, "Mathématiques", 3, 17m) };
            // T1 = séquences 1 et 2 (11), T2 = séquence 3 (17) : annuelle = 14 (et non 13 = moyenne des trois notes).
            var r = SchoolReportCalculator.Compute(subjects, new[] { 1 }, new[] { new[] { 1, 2 }, new[] { 3 } }, grades);
            Assert.Equal(14m, r.Students.Single().Average);
            Assert.Equal(new decimal?[] { 11m, 17m }, r.Students.Single().Subjects.Single().SequenceScores);
        }

        [Fact]
        public void Rang_olympique_avec_ex_aequo_et_eleve_sans_note_non_classe()
        {
            var subjects = new[] { new SchoolReportCalculator.Subject("Mathématiques", 1m) };
            var grades = new[]
            {
                G(1, "Mathématiques", 1, 15m), G(2, "Mathématiques", 1, 12m), G(3, "Mathématiques", 1, 15m),
                G(4, "Mathématiques", 1, 9m),
            };
            var r = SchoolReportCalculator.Compute(subjects, new[] { 1, 2, 3, 4, 5 }, new[] { new[] { 1 } }, grades);
            var byId = r.Students.ToDictionary(s => s.StudentId);
            Assert.Equal((1, true), (byId[1].Rank!.Value, byId[1].ExAequo));
            Assert.Equal((1, true), (byId[3].Rank!.Value, byId[3].ExAequo));
            Assert.Equal((3, false), (byId[2].Rank!.Value, byId[2].ExAequo));
            Assert.Equal(4, byId[4].Rank);
            Assert.Null(byId[5].Rank);
            Assert.Equal(5, r.Class.Students);
            Assert.Equal(4, r.Class.Ranked);
            Assert.Equal(12.75m, r.Class.ClassAverage);
            Assert.Equal(15m, r.Class.Highest);
            Assert.Equal(9m, r.Class.Lowest);
            Assert.Equal(3, r.Class.Passed);
            Assert.Equal(75m, r.Class.PassRate);
            Assert.Null(byId[4].Distinction); // 9 : ni distinction ni avertissement
        }

        [Theory]
        [InlineData("fr")]
        [InlineData("en")]
        public void Bulletin_pdf_une_page_par_eleve(string lang)
        {
            QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
            var grades = new[] { G(1, "Mathématiques", 1, 14m), G(2, "Mathématiques", 1, 9m), G(1, "Français", 2, 11m) };
            var results = SchoolReportCalculator.Compute(Subjects, new[] { 1, 2 }, new[] { new[] { 1 }, new[] { 2 } }, grades);
            var report = new Backend.Services.SchoolReportCards.Report(1, "Collège Test", "Douala", null, 7, "6e A", "2026-2027",
                3, "term", "Trimestre 1", new[] { "Séquence 1", "Séquence 2" },
                new[] { new Backend.Services.SchoolReportCards.StudentInfo(1, "Awa Ngono", "MAT-01"), new Backend.Services.SchoolReportCards.StudentInfo(2, "Paul Eto", null) },
                results, new Dictionary<int, Backend.Services.SchoolReportCards.Absences> { [1] = new(2, 1, 1), [2] = new(0, 0, 0) }, null);
            var all = Backend.Services.SchoolReportCardPdf.Render(report, null, lang);
            var one = Backend.Services.SchoolReportCardPdf.Render(report, new[] { 2 }, lang);
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(all, 0, 4));
            Assert.True(all.Length > one.Length);
        }

        [Theory]
        [InlineData(18.0, "excellent")]
        [InlineData(16.5, "very_good")]
        [InlineData(14.0, "good")]
        [InlineData(12.0, "fairly_good")]
        [InlineData(10.0, "fair")]
        [InlineData(9.99, "insufficient")]
        [InlineData(5.0, "weak")]
        [InlineData(4.99, "very_weak")]
        public void Appreciation_par_tranche(double avg, string expected) =>
            Assert.Equal(expected, SchoolReportCalculator.AppreciationFor((decimal)avg));

        [Theory]
        [InlineData(16.0, "congratulations")]
        [InlineData(14.0, "encouragements")]
        [InlineData(12.0, "honour_roll")]
        [InlineData(10.0, null)]
        [InlineData(7.99, "warning")]
        public void Distinction_par_tranche(double avg, string? expected) =>
            Assert.Equal(expected, SchoolReportCalculator.DistinctionFor((decimal)avg));
    }
}
