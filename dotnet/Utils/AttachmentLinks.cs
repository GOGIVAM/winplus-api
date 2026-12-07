using Backend.Services;
using Microsoft.AspNetCore.Http;

namespace Backend.Utils;

/// <summary>
/// Lien de lecture d'une pièce jointe de messagerie (07/12/2026). Le destinataire d'un fichier
/// n'arrivait pas à l'ouvrir :
///   - un fichier du bucket était servi par son URL publique, illisible si la bucket policy ne
///     couvre pas le préfixe chat-attachments/ (« AccessDenied ») ; on renvoie désormais une URL
///     signée valable quelques heures, lisible quelle que soit la policy, et le fichier n'a plus
///     besoin d'être public ;
///   - un fichier enregistré en repli local avait une adresse relative (« /uploads/… ») que le site
///     résolvait sur son propre domaine (404) : elle devient absolue, sur l'hôte de l'API.
/// Toute autre adresse est rendue telle quelle.
/// </summary>
public static class AttachmentLinks
{
    public static readonly TimeSpan ReadTtl = TimeSpan.FromHours(6);

    public static string? ForReader(string? url, IStorageService? storage, HttpRequest? request)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;

        if (url.StartsWith("/", StringComparison.Ordinal) && request != null)
        {
            var host = request.Host.Value ?? "";
            var local = host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || host.StartsWith("127.0.0.1", StringComparison.Ordinal);
            // Derrière le proxy, la requête arrive en http : l'API publique est toujours en https.
            return $"{(local ? request.Scheme : "https")}://{host}{url}";
        }

        if (storage == null) return url;
        var bucketPrefix = $"https://{storage.Bucket}.s3.{storage.Region}.amazonaws.com/";
        if (!string.IsNullOrWhiteSpace(storage.Bucket) && url.StartsWith(bucketPrefix, StringComparison.OrdinalIgnoreCase))
        {
            try { return storage.PresignGetUrl(url, ReadTtl); }
            catch { return url; }
        }
        return url;
    }
}
