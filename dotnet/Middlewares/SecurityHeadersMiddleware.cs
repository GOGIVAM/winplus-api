namespace Backend.Middlewares;

/// <summary>
/// En-têtes de sécurité HTTP sur toutes les réponses de l'API (audit du 30/11, défense en profondeur).
/// Posés au départ de la réponse (OnStarting) pour survivre à un gestionnaire d'erreurs qui la vide,
/// sans écraser un en-tête déjà choisi par une action. Pas de Content-Security-Policy : l'API sert du JSON.
/// HSTS sans includeSubDomains : l'API est servie sous /api du domaine principal, l'option engagerait
/// tous les sous-domaines pour un an (à décider avec l'infrastructure).
/// </summary>
public class SecurityHeadersMiddleware
{
    private readonly RequestDelegate _next;

    public static readonly (string Name, string Value)[] Headers =
    {
        ("X-Content-Type-Options", "nosniff"),
        ("X-Frame-Options", "DENY"),
        ("Referrer-Policy", "no-referrer"),
        ("Strict-Transport-Security", "max-age=31536000"),
    };

    public SecurityHeadersMiddleware(RequestDelegate next) => _next = next;

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            foreach (var (name, value) in Headers)
                if (!context.Response.Headers.ContainsKey(name))
                    context.Response.Headers[name] = value;
            return Task.CompletedTask;
        });
        return _next(context);
    }
}

public static class SecurityHeadersMiddlewareExtensions
{
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app)
        => app.UseMiddleware<SecurityHeadersMiddleware>();
}
