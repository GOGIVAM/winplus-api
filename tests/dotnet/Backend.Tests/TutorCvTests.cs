using System;
using System.Collections.Generic;
using Backend.Controllers;
using Xunit;

namespace Backend.Tests
{
    /// <summary>CV des tuteurs (07/12/2026) : règles de validation des lignes du parcours.</summary>
    public class TutorCvTests
    {
        private static TutorCvEntryDto Row(string kind = "education", string title = "Licence de mathématiques",
            int? start = 2015, int? end = 2018, bool current = false) =>
            new(null, kind, title, "Université de Yaoundé I", "Yaoundé", start, end, current, null);

        [Fact]
        public void ValidRows_AreAccepted()
        {
            Assert.Null(TutorCvController.Validate(new List<TutorCvEntryDto>
            {
                Row(),
                Row("experience", "Professeur de mathématiques", 2019, null, current: true),
                Row("certification", "Certificat d'aptitude pédagogique", null, null),
            }));
        }

        [Fact]
        public void UnknownKind_EmptyTitle_AndReversedYears_AreRefused()
        {
            Assert.NotNull(TutorCvController.Validate(new[] { Row(kind: "hobby") }));
            Assert.NotNull(TutorCvController.Validate(new[] { Row(title: "  ") }));
            Assert.NotNull(TutorCvController.Validate(new[] { Row(start: 2020, end: 2018) }));
            Assert.NotNull(TutorCvController.Validate(new[] { Row(start: 1900) }));
            Assert.NotNull(TutorCvController.Validate(new[] { Row(end: DateTime.UtcNow.Year + 20) }));
        }

        [Fact]
        public void CurrentRow_IgnoresEndYear()
        {
            Assert.Null(TutorCvController.Validate(new[] { Row(start: 2020, end: 2010, current: true) }));
        }
    }
}
