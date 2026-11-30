using System.Security.Cryptography;
using Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Utils;

/// <summary>
/// Codes d'invitation des groupes (groupes d'étude et groupes d'établissement, même table StudyGroups),
/// rejoignables par POST /api/study-groups/join. Audit des accès du 30/11 : les groupes d'établissement
/// recevaient 6 caractères hexadécimaux (16,7 millions de codes) et les groupes d'étude un tirage non
/// cryptographique (Random.Shared). Désormais : 8 caractères tirés par RandomNumberGenerator sur un alphabet
/// de 32 signes sans caractères ambigus (0/O, 1/I), soit environ 1 100 milliards de codes.
/// Les anciens codes en base restent valides.
/// </summary>
public static class JoinCodes
{
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int Length = 8;

    public static string Generate()
    {
        Span<char> code = stackalloc char[Length];
        for (var i = 0; i < Length; i++)
            code[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(code);
    }

    /// <summary>Code absent de la table (quelques essais suffisent vu la taille de l'espace).</summary>
    public static async Task<string> GenerateUniqueAsync(ApplicationDbContext db)
    {
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var code = Generate();
            if (!await db.StudyGroups.AnyAsync(g => g.JoinCode == code)) return code;
        }
        throw new InvalidOperationException("Impossible de tirer un code de groupe libre.");
    }
}
