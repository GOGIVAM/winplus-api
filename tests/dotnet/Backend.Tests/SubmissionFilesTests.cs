using Backend.Utils;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Backend.Tests;

/// <summary>Règles du fichier d'une copie de devoir (07/12/2026).</summary>
public class SubmissionFilesTests
{
    private static IFormFile File(string name, long length) =>
        new FormFile(new MemoryStream(new byte[Math.Min(length, 16)]), 0, length, "file", name);

    [Theory]
    [InlineData("copie.pdf")]
    [InlineData("photo.JPG")]
    [InlineData("scan.png")]
    [InlineData("devoir.docx")]
    public void Accepte_les_copies_usuelles(string name) =>
        Assert.Null(SubmissionFiles.Validate(File(name, 1024)));

    [Theory]
    [InlineData("virus.exe")]
    [InlineData("page.html")]
    [InlineData("sans_extension")]
    public void Refuse_les_autres_types(string name) =>
        Assert.NotNull(SubmissionFiles.Validate(File(name, 1024)));

    [Fact]
    public void Refuse_un_fichier_vide_ou_absent()
    {
        Assert.NotNull(SubmissionFiles.Validate(null));
        Assert.NotNull(SubmissionFiles.Validate(File("copie.pdf", 0)));
    }

    [Fact]
    public void Refuse_un_fichier_trop_lourd() =>
        Assert.NotNull(SubmissionFiles.Validate(File("copie.pdf", SubmissionFiles.MaxBytes + 1)));
}
