using System.Text.Json;
using System.Text.Json.Nodes;
using Backend.Services.Translation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace Backend.Services.Localization;

/// <summary>
/// Rédige les refus de l'API dans la langue de la requête et leur donne un code stable, sans toucher aux contrôleurs.
///
/// Toute réponse d'erreur (statut 400 et plus) dont le corps est un objet JSON passe ici. Pour ses champs
/// <c>error</c> et <c>message</c>, si le texte figure au catalogue (<see cref="ApiMessageCatalog"/>) :
///  - il est remplacé par la rédaction de la langue demandée (<see cref="ContentLanguage"/> : <c>?lang=</c>, puis
///    langue du compte, puis <c>Accept-Language</c>) ;
///  - le champ <c>code</c> est ajouté s'il n'existe pas.
///
/// Garanties (revues avec l'audit de sécurité du 30/11/2026) :
///  - le statut HTTP, les en-têtes et tous les autres champs sont inchangés ;
///  - un <c>code</c> ou un <c>errorCode</c> déjà présent n'est JAMAIS modifié ni doublé : le site et le mobile prennent
///    des décisions dessus (TWO_FACTOR_INVALID, enfant_non_lie, not_eligible, below_minimum…) ;
///  - un texte absent du catalogue sort tel quel : le filtre n'invente ni n'enrichit aucun message ;
///  - les réponses réussies ne sont pas touchées (elles peuvent porter des contenus rédigés par les utilisateurs).
/// </summary>
public sealed class ErrorMessageLocalizationFilter : IAsyncResultFilter
{
    private static readonly string[] MessageFields = { "error", "message" };
    private static readonly string[] CodeFields = { "code", "errorCode" };

    private readonly JsonSerializerOptions _json;

    public ErrorMessageLocalizationFilter(IOptions<Microsoft.AspNetCore.Mvc.JsonOptions> mvcJson) => _json = mvcJson.Value.JsonSerializerOptions;

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (context.Result is ObjectResult { Value: not null } result && result.StatusCode is >= 400
            && result.Value is not string && result.Value is not byte[] && result.Value is not ProblemDetails)
        {
            try
            {
                var node = result.Value as JsonNode ?? JsonSerializer.SerializeToNode(result.Value, result.Value.GetType(), _json);
                if (node is JsonObject obj)
                {
                    var lang = await ContentLanguage.ResolveAsync(context.HttpContext, context.HttpContext.RequestAborted);
                    if (Apply(obj, lang))
                    {
                        result.Value = obj;
                        result.DeclaredType = typeof(JsonNode);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Un corps qui ne se sérialise pas, une langue illisible : la réponse d'origine part telle quelle.
            }
        }
        await next();
    }

    /// <summary>
    /// Applique le catalogue à un corps d'erreur. Renvoie vrai si quelque chose a changé (exposé pour les tests).
    /// </summary>
    public static bool Apply(JsonObject body, string lang)
    {
        var changed = false;
        string? code = null;
        foreach (var (key, child) in body.ToList())
        {
            if (!MessageFields.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            if (child is not JsonValue v || !v.TryGetValue<string>(out var text)) continue;
            var found = ApiMessageCatalog.Find(text);
            if (found == null) continue;
            code ??= found.Code;
            var localized = found.For(lang);
            if (!string.Equals(localized, text, StringComparison.Ordinal)) { body[key] = localized; changed = true; }
        }
        if (code != null && !body.Any(p => CodeFields.Contains(p.Key, StringComparer.OrdinalIgnoreCase)))
        {
            body["code"] = code;
            changed = true;
        }
        return changed;
    }
}
