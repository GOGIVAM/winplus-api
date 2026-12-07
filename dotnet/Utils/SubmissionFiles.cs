using Backend.Services;
using Microsoft.AspNetCore.Http;

namespace Backend.Utils;

/// <summary>
/// Fichier d'une copie de devoir (07/12/2026). Avant, ni l'élève ni le professeur ne pouvaient
/// téléverser la copie : l'élève ne rendait qu'un texte, le professeur devait coller une adresse
/// de fichier. Le fichier est rangé sous assignment-submissions/{devoir}/{élève}/ dans le bucket
/// privé ; il est relu par un lien signé (<see cref="AttachmentLinks.ForReader"/>), jamais public.
/// </summary>
public static class SubmissionFiles
{
    public const long MaxBytes = 20L * 1024 * 1024;

    public static readonly string[] AllowedExtensions =
    {
        ".pdf", ".jpg", ".jpeg", ".png", ".webp", ".heic", ".doc", ".docx", ".odt", ".txt",
    };

    /// <summary>Message d'erreur si le fichier est refusé, null s'il est acceptable.</summary>
    public static string? Validate(IFormFile? file)
    {
        if (file == null || file.Length == 0) return "Aucun fichier fourni.";
        if (file.Length > MaxBytes) return $"Fichier trop volumineux (max {MaxBytes / (1024 * 1024)} Mo).";
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedExtensions.Contains(ext))
            return $"Type de fichier non accepté ({string.Join(", ", AllowedExtensions)}).";
        return null;
    }

    /// <summary>Enregistre le fichier et renvoie son adresse brute (à stocker telle quelle).</summary>
    public static async Task<string> PutAsync(IStorageService storage, IFormFile file, int assignmentId, int studentId, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        var key = $"assignment-submissions/{assignmentId}/{studentId}/{Guid.NewGuid():N}{ext}";
        await using var stream = file.OpenReadStream();
        return await storage.PutAsync(stream, key, file.ContentType, ct);
    }
}
