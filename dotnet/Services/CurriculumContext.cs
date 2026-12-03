using Microsoft.EntityFrameworkCore;
using Backend.Data;

namespace Backend.Services;

/// <summary>
/// Classe suivie dans « Mon programme » (CurriculumSelections), mise en forme
/// pour les consignes de WinAI : quiz et fiches générés, discussion.
/// Le référentiel des chapitres vit côté site : le site envoie lui-même, avec
/// la demande, le résumé de ce que l'élève étudie (ProgrammeContext).
/// </summary>
public static class CurriculumContext
{
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["6e"] = "6ème", ["5e"] = "5ème", ["4e"] = "4ème", ["3e"] = "3ème",
        ["2nde"] = "Seconde", ["1ere"] = "Première", ["tle"] = "Terminale",
        ["tc1"] = "1ère année", ["tc2"] = "2ème année", ["tc3"] = "3ème année", ["tc4"] = "4ème année",
        ["tc2nde"] = "Seconde", ["tc1ere"] = "Première", ["tctle"] = "Terminale",
        ["f1"] = "Form 1", ["f2"] = "Form 2", ["f3"] = "Form 3", ["f4"] = "Form 4", ["f5"] = "Form 5",
        ["ls"] = "Lower Sixth", ["us"] = "Upper Sixth",
        ["tf1"] = "Technical Year 1", ["tf2"] = "Technical Year 2", ["tf3"] = "Technical Year 3", ["tf4"] = "Technical Year 4",
        ["l1"] = "Licence 1", ["l2"] = "Licence 2", ["l3"] = "Licence 3",
        ["m1"] = "Master 1", ["m2"] = "Master 2", ["doc"] = "Doctorat",
        ["prepa1"] = "Prépa 1", ["prepa2"] = "Prépa 2",
        ["ing1"] = "Cycle ingénieur 1", ["ing2"] = "Cycle ingénieur 2", ["ing3"] = "Cycle ingénieur 3",
        ["bts1"] = "BTS 1", ["bts2"] = "BTS 2", ["hnd1"] = "HND 1", ["hnd2"] = "HND 2", ["dut1"] = "DUT 1", ["dut2"] = "DUT 2",
        ["med1"] = "Santé, année 1", ["med2"] = "Santé, année 2", ["med3"] = "Santé, année 3", ["med4"] = "Santé, année 4",
        ["med5"] = "Santé, année 5", ["med6"] = "Santé, année 6", ["med7"] = "Santé, année 7",
    };

    private static bool IsUniversity(string level) => level is "l1" or "l2" or "l3" or "m1" or "m2" or "doc";
    private static bool IsShortCycle(string level) => level.StartsWith("bts") || level.StartsWith("hnd") || level.StartsWith("dut");

    /// <summary>Niveau du profil qui désigne le supérieur (« Licence 2 », « Cycle ingénieur 1 », « BTS 1 »…).</summary>
    private static readonly System.Text.RegularExpressions.Regex HigherEdLabel = new(
        @"^\s*(licence|master|doctorat|prépa|prepa|cycle ingénieur|cycle ingenieur|bts|hnd|dut|santé|sante)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Classe du supérieur : pas de programme officiel commun, la filière du profil fait foi.</summary>
    public static bool IsHigherEd(string? level) =>
        !string.IsNullOrEmpty(level)
        && (IsUniversity(level) || level.StartsWith("prepa") || level.StartsWith("ing") || IsShortCycle(level) || level.StartsWith("med"));

    /// <summary>Sous-système de la classe, pour que WinAI suive le bon programme et la bonne langue.</summary>
    private static string SystemOf(string level) =>
        level.StartsWith("tc") ? "enseignement technique francophone"
        : level is "tf1" or "tf2" or "tf3" or "tf4" ? "enseignement technique anglophone (premier cycle)"
        : level is "f1" or "f2" or "f3" or "f4" or "f5" or "ls" or "us" ? "sous-système anglophone (GCE)"
        : IsUniversity(level) ? "enseignement supérieur, université (système LMD)"
        : level.StartsWith("prepa") ? "enseignement supérieur, école d'ingénieurs, cycle préparatoire de deux ans"
        : level.StartsWith("ing") ? "enseignement supérieur, école d'ingénieurs, cycle ingénieur de trois ans après deux ans de prépa"
        : IsShortCycle(level) ? "enseignement supérieur, cycle court professionnel"
        : level.StartsWith("med") ? "enseignement supérieur, études de médecine et de santé"
        : "enseignement général francophone";

    /// <summary>« Terminale C », « 4ème »… ou null si l'élève n'a pas choisi de classe.</summary>
    public static async Task<string?> LevelLabelAsync(ApplicationDbContext db, int userId, CancellationToken ct = default)
    {
        var sel = await db.CurriculumSelections.AsNoTracking()
            .Where(s => s.UserId == userId)
            .Select(s => new { s.Level, s.Series })
            .FirstOrDefaultAsync(ct);
        if (sel == null || !Labels.TryGetValue(sel.Level, out var label)) return null;
        return string.IsNullOrWhiteSpace(sel.Series) ? label : $"{label} {sel.Series}";
    }

    /// <summary>Niveau à donner à WinAI : la classe du programme si elle est connue, sinon celle du profil.</summary>
    public static async Task<string?> GradeAsync(ApplicationDbContext db, int userId, string? profileLevel, CancellationToken ct = default)
    {
        var label = await LevelLabelAsync(db, userId, ct);
        if (label == null)
        {
            // Pas de classe dans « Mon programme » (application mobile, primaire, concours) : le niveau du
            // profil, avec la filière pour un étudiant du supérieur.
            if (string.IsNullOrWhiteSpace(profileLevel) || !HigherEdLabel.IsMatch(profileLevel)) return profileLevel;
            var spec = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Specialization).FirstOrDefaultAsync(ct);
            return string.IsNullOrWhiteSpace(spec) ? profileLevel : $"{profileLevel}, filière {spec.Trim()} (enseignement supérieur, Cameroun)";
        }
        var level = await db.CurriculumSelections.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Level).FirstOrDefaultAsync(ct) ?? "";
        if (!IsHigherEd(level))
            return $"{label} ({SystemOf(level)}, programme officiel camerounais, MINESEC)";

        // Supérieur : la filière du profil précise ce que l'étudiant étudie.
        var filiere = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Specialization).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(filiere)
            ? $"{label} ({SystemOf(level)}, Cameroun)"
            : $"{label}, filière {filiere.Trim()} ({SystemOf(level)}, Cameroun)";
    }

    /// <summary>
    /// Nettoie le résumé envoyé par le site (texte libre, borné) avant de le
    /// joindre aux objectifs transmis à WinAI.
    /// </summary>
    public static string? Sanitize(string? programmeContext)
    {
        if (string.IsNullOrWhiteSpace(programmeContext)) return null;
        var s = new string(programmeContext.Where(c => !char.IsControl(c) || c == ' ').ToArray()).Trim();
        if (s.Length > 1200) s = s[..1200];
        return s.Length == 0 ? null : $"Suivre le programme officiel : {s}";
    }
}
