using System.Security.Claims;

namespace Backend.Extensions;

/// <summary>
/// Superadministrateur (décision de Georges, audit des accès du 30/11) : seul autorisé à agir sur un autre
/// administrateur (modifier, changer le rôle, suspendre, réactiver, supprimer, réinitialiser le mot de passe,
/// fermer les sessions). En base, son compte a le rôle <c>super_admin</c> ; partout ailleurs il est traité
/// comme un administrateur : son jeton et les réponses de connexion portent le rôle « admin » et un marqueur
/// <c>super_admin=true</c>, pour que les règles existantes (politique AdminOnly, Roles = "admin", tests du
/// site) restent valides sans modification. Le rôle ne s'attribue pas par l'API : il se pose en base.
/// </summary>
public static class SuperAdmin
{
    public const string Role = "super_admin";
    public const string ClaimType = "super_admin";

    /// <summary>Rôle à mettre dans le jeton et les réponses : « admin » pour un superadministrateur.</summary>
    public static string? TokenRole(string? role) =>
        string.Equals(role?.Trim(), Role, StringComparison.OrdinalIgnoreCase) ? "admin" : role;

    public static bool IsRole(string? role) => string.Equals(role?.Trim(), Role, StringComparison.OrdinalIgnoreCase);

    /// <summary>Rôle d'administration (admin ou superadmin) tel qu'enregistré en base.</summary>
    public static bool IsAdminRole(string? role) =>
        IsRole(role) || string.Equals(role?.Trim(), "admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Le jeton de l'appelant porte le marqueur de superadministrateur.</summary>
    public static bool IsSuperAdmin(this ClaimsPrincipal user) =>
        string.Equals(user.FindFirst(ClaimType)?.Value, "true", StringComparison.OrdinalIgnoreCase);
}
