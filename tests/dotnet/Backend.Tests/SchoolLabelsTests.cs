using Backend.Utils;
using Xunit;

namespace Backend.Tests;

public class SchoolLabelsTests
{
    [Theory]
    [InlineData("Troisieme", "3ème")]
    [InlineData("troisième", "3ème")]
    [InlineData("3eme", "3ème")]
    [InlineData("Premiere D", "Première D")]
    [InlineData("Baccalaureat C", "Baccalauréat C")]
    [InlineData("BEPC / entree ENSET", "BEPC / entrée ENSET")]
    [InlineData("Ecole normale", "École normale")]
    [InlineData("Terminale C", "Terminale C")]
    [InlineData("Lower Sixth", "Lower Sixth")]
    [InlineData("Premier cycle", "Premier cycle")]
    // Classes du supérieur envoyées par le site : gardées telles quelles.
    [InlineData("Licence 2", "Licence 2")]
    [InlineData("Cycle ingénieur 1", "Cycle ingénieur 1")]
    [InlineData("Prépa 2", "Prépa 2")]
    [InlineData("Santé, année 3", "Santé, année 3")]
    [InlineData(null, null)]
    public void Libelles_accentues(string? saisi, string? attendu) => Assert.Equal(attendu, SchoolLabels.Normalize(saisi));

    [Theory]
    // Pas de série ni de filière : primaire, collège, première année technique, Form 1 à 5.
    [InlineData("CM2", false)]
    [InlineData("Class 6", false)]
    [InlineData("6ème", false)]
    [InlineData("3ème", false)]
    [InlineData("Form 4", false)]
    [InlineData("1ère année", false)]
    [InlineData("Technical Year 1", false)]
    // Une série, une spécialité ou une filière est attendue.
    [InlineData("3ème année ELEQ", true)]
    [InlineData("4ème année", true)]
    [InlineData("2nde C", true)]
    [InlineData("1ère D", true)]
    [InlineData("Terminale C", true)]
    [InlineData("Lower Sixth", true)]
    [InlineData("Licence 2", true)]
    [InlineData("Cycle ingénieur 1", true)]
    [InlineData("Préparation Concours", true)]
    [InlineData(null, true)]
    public void Serie_ou_filiere_attendue(string? niveau, bool attendue) => Assert.Equal(attendue, SchoolLabels.NeedsSpecialization(niveau));
}
