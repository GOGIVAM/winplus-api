using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// 01/12/2026 : les droits WinAI posés par le seed d'une base neuve suivent la règle de Georges (fonctions WinAI
    /// sur les plans payants) : pièces jointes sur tous les paliers payants élève, parent et professeur, jamais sur
    /// Gratuit ; fiches recto verso aussi sur le parent Basique. Sans ça, un reseed refaisait le trou corrigé à la
    /// main en production le 01/12.
    /// </summary>
    public class WinAiSeedRightsTests
    {
        private static string Sql(string name)
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                var c = Path.Combine(d.FullName, "dotnet", "Migrations", name);
                if (File.Exists(c)) return File.ReadAllText(c);
            }
            throw new FileNotFoundException(name);
        }

        private static string Family(string sql, string key)
        {
            var m = Regex.Match(sql, @"grid97b_family\('" + Regex.Escape(key) + @"'.*?\]\);", RegexOptions.Singleline);
            Assert.True(m.Success, key);
            return m.Value;
        }

        [Theory]
        [InlineData("student-standard"), InlineData("student-premium"), InlineData("student-ultime")]
        [InlineData("parent-basique"), InlineData("parent-famille"), InlineData("parent-famille-plus")]
        [InlineData("teacher-fondateur"), InlineData("teacher-pro"), InlineData("teacher-expert")]
        public void PalierPayant_PiecesJointesOuvertes(string key) =>
            Assert.Contains("'ai.feature.attachments','true'", Family(Sql("SQL_Subscriptions97bGrid.sql"), key));

        [Theory]
        [InlineData("student-free"), InlineData("parent-free"), InlineData("teacher-free")]
        public void Gratuit_PiecesJointesFermees(string key) =>
            Assert.Contains("'ai.feature.attachments','false'", Family(Sql("SQL_Subscriptions97bGrid.sql"), key));

        [Fact]
        public void FichesRectoVerso_ParentBasiqueCommeLesAutresParentsPayants()
        {
            var sql = Sql("SQL_WinAiProductions.sql");
            foreach (var key in new[] { "parent-basique", "parent-famille", "parent-famille-plus" })
                Assert.Contains($"'{key}'", sql);
            Assert.DoesNotContain("'parent-free'", sql);
        }
    }
}
