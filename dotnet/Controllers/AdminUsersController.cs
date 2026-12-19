using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Services;
using BC = BCrypt.Net.BCrypt;

using Backend.Utils;

namespace Backend.Controllers;

// ═══════════════════════════════════════════════════════════════════════════
//  DTOs
// ═══════════════════════════════════════════════════════════════════════════

/// <summary>Ligne de la table « Gestion des utilisateurs » du dashboard admin.</summary>
public class AdminUserRowDto
{
    public int Id { get; set; }
    /// <summary>Identifiant public (plan UUID, lot 2b) : à utiliser dans les liens.</summary>
    public Guid PublicId { get; set; }
    public string Email { get; set; } = "";
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string Role { get; set; } = "student";
    /// <summary>active | suspended | deleted</summary>
    public string Status { get; set; } = "active";
    public bool IsEmailVerified { get; set; }

    // Présence  calculée côté serveur, jamais côté client
    public bool IsOnline { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public int ActiveSessions { get; set; }

    // Abonnement / paiement
    /// <summary>paid | trial | unpaid | expired | refunded</summary>
    public string PaymentState { get; set; } = "unpaid";
    public string? PlanName { get; set; }
    public DateTime? SubscriptionEndsAt { get; set; }
    public decimal TotalPaid { get; set; }
    public int OrdersCount { get; set; }

    // Contexte de connexion
    public string? LastIp { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? Device { get; set; }

    public string? AvatarUrl { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class AdminPagedDto<T>
{
    public List<T> Items { get; set; } = new();
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
}

public class AdminUserStatsDto
{
    public int Total { get; set; }
    public int Online { get; set; }
    public int Active { get; set; }
    public int Suspended { get; set; }
    public int Paying { get; set; }
    public int Unpaid { get; set; }
    public int NewToday { get; set; }
    public decimal Revenue { get; set; }
}

public class AdminUserSessionDto
{
    public int Id { get; set; }
    public string? Device { get; set; }
    public string? Browser { get; set; }
    public string? Ip { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public bool IsCurrent { get; set; }
    public bool IsActive { get; set; }
}

public class AdminUserPaymentDto
{
    public int Id { get; set; }
    public string? Reference { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "XAF";
    public string? Method { get; set; }
    public string Status { get; set; } = "";
    public string? PlanName { get; set; }
    public DateTime? PaidAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class AdminUserActivityDto
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTime At { get; set; }
}

public class AdminCreateUserRequest
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string Email { get; set; } = "";
    public string? Phone { get; set; }
    public string Role { get; set; } = "student";
    public string? Password { get; set; }
    public bool SendInvite { get; set; } = true;
}

public class AdminUpdateUserRequest
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Role { get; set; }
    /// <summary>active | suspended</summary>
    public string? Status { get; set; }
}

public class AdminSetRoleRequest
{
    public string Role { get; set; } = "student";

    /// <summary>Lot 9.7a (18.1) : motif obligatoire, inscrit au journal d'audit.</summary>
    public string? Reason { get; set; }
}

public class AdminSuspendRequest
{
    /// <summary>Lot 9.7a (18.1) : motif obligatoire, inscrit au journal d'audit.</summary>
    public string? Reason { get; set; }
}

/// <summary>Motif d'une action sensible (réactivation, suppression).</summary>
public class AdminReasonRequest
{
    public string? Reason { get; set; }
}

public class AdminGrantSubscriptionRequest
{
    public int? PlanId { get; set; }
    public int Months { get; set; } = 1;
    /// <summary>Lot 9.7b : période de facturation de l'abonnement accordé (monthly par défaut).</summary>
    public string? BillingPeriod { get; set; }
    public string? Note { get; set; }
}

// ═══════════════════════════════════════════════════════════════════════════
//  Controller
// ═══════════════════════════════════════════════════════════════════════════

/// <summary>
/// Administration complète des comptes utilisateurs : CRUD, présence temps réel,
/// état de paiement, sessions, historique et octroi d'abonnement.
///
/// IMPORTANT  ce controller prend en charge TOUTES les routes « api/admin/users… ».
/// Les méthodes homonymes doivent être supprimées d'AdminController.cs
/// (voir README-admin-users.md), sinon ASP.NET lève une AmbiguousMatchException.
/// </summary>
[ApiController]
[Route("api/admin/users")]
[Produces("application/json")]
[Authorize(Policy = "AdminOnly")]
public class AdminUsersController : ControllerBase
{
    /// <summary>Une session est considérée active si vue il y a moins de 5 minutes.</summary>
    private static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Sentinelle pour trier les abonnements sans date de fin en premier
    /// (OrderByDescending). DateTime.MaxValue a Kind=Unspecified : envoyé tel
    /// quel comme paramètre dans une requête EF traduite en SQL contre une
    /// colonne timestamptz, Npgsql le rejette (500). D'où le Kind=Utc explicite.
    /// </summary>
    private static readonly DateTime MaxSortableDate = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);

    /// <summary>
    /// Rôles que l'administration peut attribuer (création, modification,
    /// changement de rôle). Décision 9.3 du suivi : <c>institution</c> est
    /// attribuable par l'administrateur uniquement ; l'inscription publique
    /// reste limitée à élève, professeur et parent.
    /// </summary>
    // Lot 9.7b (18.13) : rôle dédié « gestion des abonnements ».
    private static readonly string[] AllowedRoles = { "student", "teacher", "parent", "institution", "admin", Backend.Extensions.AuthorizationPolicies.Roles.SubscriptionManager };

    private readonly ApplicationDbContext _db;
    private readonly IEmailService _email;
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;
    private readonly ILogger<AdminUsersController> _logger;
    private readonly IAdminAuditService _audit;

    /// <summary>Longueur minimale d'un motif saisi (lot 9.7a, 18.1).</summary>
    public const int MinReasonLength = 5;

    public AdminUsersController(
        ApplicationDbContext db,
        IEmailService email,
        Microsoft.Extensions.Caching.Memory.IMemoryCache cache,
        ILogger<AdminUsersController> logger,
        IAdminAuditService audit)
    {
        _db = db;
        _email = email;
        _cache = cache;
        _logger = logger;
        _audit = audit;
    }

    private static bool HasReason(string? reason) => !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length >= MinReasonLength;

    private IActionResult ReasonRequired() =>
        BadRequest(new { code = "reason_required", error = $"Un motif d'au moins {MinReasonLength} caractères est obligatoire pour cette action." });

    private static string Label(User u)
    {
        var name = $"{u.FirstName} {u.LastName}".Trim();
        return string.IsNullOrWhiteSpace(name) ? u.Email : $"{name} ({u.Email})";
    }

    /// <summary>
    /// Garde-fou : la plateforme garde toujours au moins un administrateur
    /// actif. Retirer le rôle, suspendre ou supprimer le dernier est refusé.
    /// </summary>
    private async Task<bool> IsLastActiveAdminAsync(User user) =>
        Backend.Extensions.SuperAdmin.IsAdminRole(user.Role)
        && user.IsActive && !user.IsDeleted
        && !await _db.Users.AnyAsync(u => u.Id != user.Id && (u.Role == "admin" || u.Role == Backend.Extensions.SuperAdmin.Role) && u.IsActive && !u.IsDeleted);

    /// <summary>
    /// Décision de Georges (audit des accès du 30/11) : un administrateur ne peut pas modifier, rétrograder,
    /// suspendre, réactiver, supprimer, réinitialiser le mot de passe ni fermer les sessions d'un autre
    /// administrateur ou du superadministrateur : seul le superadministrateur agit sur ces comptes.
    /// </summary>
    private IActionResult? SuperAdminRequiredFor(User target) =>
        // Son propre compte : couvert par les garde-fous existants (pas de suspension ni de suppression de soi).
        target.Id != CurrentAdminId()
        && Backend.Extensions.SuperAdmin.IsAdminRole(target.Role) && !Backend.Extensions.SuperAdmin.IsSuperAdmin(User)
            ? StatusCode(403, new { code = "super_admin_required", error = "Seul le superadministrateur peut agir sur un compte administrateur." })
            : null;

    private IActionResult LastAdminRefused() =>
        Conflict(new { code = "last_admin", error = "Action refusée : ce compte est le dernier administrateur actif de la plateforme." });

    /// <summary>
    /// Fait prendre effet immédiatement un changement d'état de compte
    /// (Module 20) : la revalidation par requête s'appuie sur un cache court,
    /// que l'on invalide ici pour ne pas laisser jusqu'à 30 secondes d'accès
    /// à un compte que l'administrateur vient de suspendre ou de supprimer.
    /// </summary>
    private void InvalidateAccountStatus(int userId) =>
        Backend.Middlewares.AccountStatusMiddleware.Invalidate(_cache, userId);

    private int? CurrentAdminId()
    {
        var raw = User.FindFirst("sub")?.Value
               ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return int.TryParse(raw, out var id) ? id : null;
    }

    // ── Projection ──────────────────────────────────────────────────────────

    /// <summary>
    /// Agrégats par utilisateur. Tout est calculé en base : présence, montant
    /// encaissé, abonnement courant. Aucune valeur simulée.
    /// </summary>
    private sealed class UserAggregate
    {
        public User User { get; init; } = null!;
        public UserSession? LastSession { get; init; }
        public int ActiveSessions { get; init; }
        public Subscription? Subscription { get; init; }
        public string? PlanName { get; init; }
        public decimal TotalPaid { get; init; }
        public int OrdersCount { get; init; }
    }

    private async Task<List<UserAggregate>> AggregateAsync(List<User> users, DateTime now)
    {
        var ids = users.Select(u => u.Id).ToList();
        var onlineSince = now - OnlineWindow;

        var sessions = await _db.UserSessions
            .Where(s => s.UserId != 0 && ids.Contains(s.UserId))
            .ToListAsync();

        var subs = await _db.Subscriptions
            .Where(s => ids.Contains(s.UserId) && !s.IsDeleted)
            .ToListAsync();

        var planIds = subs.Select(s => s.PricingPlanId).Distinct().ToList();
        var plans = await _db.PricingPlans
            .Where(p => planIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name })
            .ToDictionaryAsync(p => p.Id, p => p.Name);

        var paid = await _db.Payments
            .Where(p => p.UserId != null && ids.Contains(p.UserId!.Value) && p.Status == "completed")
            .GroupBy(p => p.UserId!.Value)
            .Select(g => new { UserId = g.Key, Sum = g.Sum(x => x.Amount) })
            .ToListAsync();

        var orders = await _db.Orders
            .Where(o => o.UserId != null && ids.Contains(o.UserId!.Value) && !o.IsDeleted)
            .GroupBy(o => o.UserId!.Value)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToListAsync();

        return users.Select(u =>
        {
            var userSessions = sessions.Where(s => s.UserId == u.Id).ToList();
            var currentSub = subs
                .Where(s => s.UserId == u.Id)
                .OrderByDescending(s => s.EndDate ?? DateTime.MaxValue)
                .ThenByDescending(s => s.StartDate)
                .FirstOrDefault();

            return new UserAggregate
            {
                User = u,
                LastSession = userSessions
                    .OrderByDescending(s => s.LastActivityAt)
                    .FirstOrDefault(),
                ActiveSessions = userSessions.Count(s =>
                    s.IsActive && s.LastActivityAt >= onlineSince),
                Subscription = currentSub,
                PlanName = currentSub != null && plans.TryGetValue(currentSub.PricingPlanId, out var n) ? n : null,
                TotalPaid = paid.FirstOrDefault(p => p.UserId == u.Id)?.Sum ?? 0m,
                OrdersCount = orders.FirstOrDefault(o => o.UserId == u.Id)?.Count ?? 0,
            };
        }).ToList();
    }

    private static string ResolveStatus(User u) =>
        u.IsDeleted ? "deleted" : (u.IsActive ? "active" : "suspended");

    private static string ResolvePaymentState(UserAggregate a, DateTime now)
    {
        var sub = a.Subscription;
        if (sub != null)
        {
            var status = (sub.Status ?? "").ToLowerInvariant();
            if (status == "trial")     return "trial";
            if (status == "refunded")  return "refunded";
            var stillValid = sub.EndDate == null || sub.EndDate > now;
            if (status == "active" && stillValid) return "paid";
            if (status == "cancelled" && stillValid) return "paid"; // résilié mais couvert
            return "expired";
        }
        // Aucun abonnement : on se rabat sur l'encaissement réel.
        return a.TotalPaid > 0 ? "paid" : "unpaid";
    }

    private static (string? city, string? country) SplitLocation(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return (null, null);
        var parts = location.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => (null, null),
            1 => (parts[0], null),
            _ => (parts[0], parts[^1]),
        };
    }

    private static AdminUserRowDto ToRow(UserAggregate a, DateTime now)
    {
        var u = a.User;
        var (city, country) = SplitLocation(a.LastSession?.Location);
        var name = $"{u.FirstName} {u.LastName}".Trim();

        return new AdminUserRowDto
        {
            Id = u.Id,
            PublicId = u.PublicId,
            Email = u.Email,
            FirstName = u.FirstName,
            LastName = u.LastName,
            Name = string.IsNullOrWhiteSpace(name) ? u.Email : name,
            Phone = u.Phone,
            Role = (u.Role ?? "student").ToLowerInvariant(),
            Status = ResolveStatus(u),
            IsEmailVerified = u.IsEmailVerified,

            IsOnline = a.ActiveSessions > 0,
            LastSeenAt = a.LastSession?.LastActivityAt ?? u.LastLoginAt,
            LastLoginAt = u.LastLoginAt,
            ActiveSessions = a.ActiveSessions,

            PaymentState = ResolvePaymentState(a, now),
            PlanName = a.PlanName,
            SubscriptionEndsAt = a.Subscription?.EndDate,
            TotalPaid = a.TotalPaid,
            OrdersCount = a.OrdersCount,

            LastIp = a.LastSession?.IpAddress,
            City = city ?? u.City,
            Country = country,
            Device = a.LastSession?.DeviceName ?? a.LastSession?.DeviceType,

            AvatarUrl = u.AvatarUrl ?? u.ProfileImageUrl,
            CreatedAt = u.CreatedAt,
        };
    }

    // ── GET /api/admin/users ────────────────────────────────────────────────

    /// <summary>
    /// Liste paginée avec recherche et filtres rôle / statut / paiement / présence.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? q = null,
        [FromQuery] string? role = null,
        [FromQuery] string? status = null,
        [FromQuery] string? payment = null,
        [FromQuery] bool? online = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] string? sort = null)
    {
        try
        {
            if (page < 1) page = 1;
            pageSize = Math.Clamp(pageSize, 1, 200);
            var now = DateTime.UtcNow;

            // Module 19 : le filtre de requête global masque les comptes
            // soft-deleted, donc le filtre "supprimés" ne renvoyait jamais
            // rien. On lève le filtre ici et on le réapplique explicitement
            // ci-dessous, statut par statut : le comportement par défaut
            // (sans statut demandé) reste inchangé.
            var query = _db.Users.AsNoTracking().IgnoreQueryFilters().AsQueryable();

            // Les comptes supprimés ne remontent que si on les demande.
            if (status == "deleted") query = query.Where(u => u.IsDeleted);
            else if (status == "active") query = query.Where(u => !u.IsDeleted && u.IsActive);
            else if (status == "suspended") query = query.Where(u => !u.IsDeleted && !u.IsActive);
            else query = query.Where(u => !u.IsDeleted);

            if (!string.IsNullOrWhiteSpace(role) && role != "all")
                query = query.Where(u => u.Role.ToLower() == role.ToLower());

            if (!string.IsNullOrWhiteSpace(q))
            {
                var s = q.Trim().ToLower();
                query = query.Where(u =>
                    u.Email.ToLower().Contains(s) ||
                    (u.FirstName != null && u.FirstName.ToLower().Contains(s)) ||
                    (u.LastName != null && u.LastName.ToLower().Contains(s)) ||
                    (u.Phone != null && u.Phone.Contains(s)));
            }

            query = sort switch
            {
                "name"    => query.OrderBy(u => u.FirstName).ThenBy(u => u.LastName),
                "email"   => query.OrderBy(u => u.Email),
                "oldest"  => query.OrderBy(u => u.CreatedAt),
                "lastseen" => query.OrderByDescending(u => u.LastLoginAt),
                _         => query.OrderByDescending(u => u.CreatedAt),
            };

            var needsPostFilter = online == true ||
                (!string.IsNullOrWhiteSpace(payment) && payment != "all");

            if (!needsPostFilter)
            {
                var total = await query.CountAsync();
                var pageUsers = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
                var rows = (await AggregateAsync(pageUsers, now)).Select(a => ToRow(a, now)).ToList();

                return Ok(new AdminPagedDto<AdminUserRowDto>
                {
                    Items = rows, Total = total, Page = page, PageSize = pageSize,
                });
            }

            // Présence et état de paiement sont des agrégats : on filtre après
            // projection, sur un lot borné pour ne pas charger toute la base.
            var candidates = await query.Take(5000).ToListAsync();
            var all = (await AggregateAsync(candidates, now)).Select(a => ToRow(a, now)).ToList();

            if (online == true) all = all.Where(r => r.IsOnline).ToList();
            if (!string.IsNullOrWhiteSpace(payment) && payment != "all")
                all = all.Where(r => r.PaymentState == payment).ToList();

            return Ok(new AdminPagedDto<AdminUserRowDto>
            {
                Items = all.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
                Total = all.Count,
                Page = page,
                PageSize = pageSize,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AdminUsers.List failed");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // ── GET /api/admin/users/stats ──────────────────────────────────────────

    [HttpGet("stats")]
    public async Task<IActionResult> Stats()
    {
        try
        {
            var now = DateTime.UtcNow;
            var onlineSince = now - OnlineWindow;
            var todayStart = now.Date;

            var total     = await _db.Users.CountAsync(u => !u.IsDeleted);
            var active    = await _db.Users.CountAsync(u => !u.IsDeleted && u.IsActive);
            var suspended = await _db.Users.CountAsync(u => !u.IsDeleted && !u.IsActive);
            var newToday  = await _db.Users.CountAsync(u => !u.IsDeleted && u.CreatedAt >= todayStart);

            var online = await _db.UserSessions
                .Where(s => s.IsActive && s.LastActivityAt >= onlineSince)
                .Select(s => s.UserId)
                .Distinct()
                .CountAsync();

            var paying = await _db.Subscriptions
                .Where(s => !s.IsDeleted
                         && s.Status == "active"
                         && (s.EndDate == null || s.EndDate > now))
                .Select(s => s.UserId)
                .Distinct()
                .CountAsync();

            var revenue = await _db.Payments
                .Where(p => p.Status == "completed")
                .SumAsync(p => (decimal?)p.Amount) ?? 0m;

            return Ok(new AdminUserStatsDto
            {
                Total = total,
                Online = online,
                Active = active,
                Suspended = suspended,
                Paying = paying,
                Unpaid = Math.Max(0, total - paying),
                NewToday = newToday,
                Revenue = revenue,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AdminUsers.Stats failed");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // ── GET /api/admin/users/online ─────────────────────────────────────────

    /// <summary>Comptes ayant une session active (vue < 5 min).</summary>
    [HttpGet("online")]
    public async Task<IActionResult> Online()
    {
        try
        {
            var now = DateTime.UtcNow;
            var onlineSince = now - OnlineWindow;

            var ids = await _db.UserSessions
                .Where(s => s.IsActive && s.LastActivityAt >= onlineSince)
                .Select(s => s.UserId)
                .Distinct()
                .ToListAsync();

            if (ids.Count == 0) return Ok(new List<AdminUserRowDto>());

            var users = await _db.Users
                .AsNoTracking()
                .Where(u => ids.Contains(u.Id) && !u.IsDeleted)
                .ToListAsync();

            var rows = (await AggregateAsync(users, now))
                .Select(a => ToRow(a, now))
                .OrderByDescending(r => r.LastSeenAt)
                .ToList();

            return Ok(rows);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AdminUsers.Online failed");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // ── Helpers rôles ─────────────────────────────────────────────────────
    private IQueryable<User> RoleQuery(string role, string? status, string? q)
    {
        // Même correction que la liste générale (Module 19) : sans lever le
        // filtre global, l'onglet "supprimés" des vues par rôle restait vide.
        var query = _db.Users.AsNoTracking().IgnoreQueryFilters().Where(u => u.Role == role);
        query = status switch
        {
            "active"    => query.Where(u => !u.IsDeleted && u.IsActive),
            "suspended" => query.Where(u => !u.IsDeleted && !u.IsActive),
            "deleted"   => query.Where(u => u.IsDeleted),
            _           => query.Where(u => !u.IsDeleted),
        };
        if (!string.IsNullOrWhiteSpace(q))
        {
            var s = q.Trim().ToLower();
            query = query.Where(u =>
                u.Email.ToLower().Contains(s) ||
                (u.FirstName != null && u.FirstName.ToLower().Contains(s)) ||
                (u.LastName  != null && u.LastName.ToLower().Contains(s)) ||
                (u.Phone     != null && u.Phone.Contains(s)));
        }
        return query;
    }

    private async Task<Dictionary<int, bool>> OnlineMapAsync(List<int> ids, DateTime onlineSince)
        => (await _db.UserSessions
                .Where(s => ids.Contains(s.UserId) && s.IsActive && s.LastActivityAt >= onlineSince)
                .Select(s => s.UserId).Distinct().ToListAsync())
            .ToDictionary(id => id, _ => true);

    private async Task<Dictionary<int, DateTime?>> LastSeenMapAsync(List<int> ids)
        => (await _db.UserSessions
                .Where(s => ids.Contains(s.UserId))
                .GroupBy(s => s.UserId)
                .Select(g => new { UserId = g.Key, Last = g.Max(s => s.LastActivityAt) })
                .ToListAsync())
            .ToDictionary(x => x.UserId, x => (DateTime?)x.Last);

    private async Task<Dictionary<int, decimal>> PaidMapAsync(List<int> ids)
        => (await _db.Payments
                .Where(p => p.UserId != null && ids.Contains(p.UserId!.Value) && p.Status == "completed")
                .GroupBy(p => p.UserId!.Value)
                .Select(g => new { UserId = g.Key, Sum = g.Sum(x => x.Amount) })
                .ToListAsync())
            .ToDictionary(x => x.UserId, x => x.Sum);

    /// <summary>
    /// Lot 9.7a (18.8) : gains réels d'un professeur, lus dans le registre
    /// du portefeuille (ventes catalogue, cours particuliers, affiliation,
    /// écritures confirmées) moins leurs contre-passations. La colonne
    /// « Revenus » affichait jusqu'ici ce que le professeur avait PAYÉ.
    /// </summary>
    private async Task<Dictionary<int, decimal>> EarningsMapAsync(List<int> ids)
    {
        var revenueTypes = new[] { WalletEntryTypes.CatalogSale, WalletEntryTypes.TutoringRevenue, WalletEntryTypes.AffiliateCommission };
        var gross = await _db.WalletTransactions.AsNoTracking()
            .Where(t => t.OwnerId != null && ids.Contains(t.OwnerId.Value) && t.OwnerType != WalletOwnerTypes.Platform
                     && t.Status == WalletEntryStatus.Confirmed && revenueTypes.Contains(t.EntryType))
            .GroupBy(t => t.OwnerId!.Value)
            .Select(g => new { UserId = g.Key, Sum = g.Sum(t => t.Amount) })
            .ToListAsync();
        var reversals = await _db.WalletTransactions.AsNoTracking()
            .Where(r => r.OwnerId != null && ids.Contains(r.OwnerId.Value) && r.EntryType == WalletEntryTypes.Reversal
                     && r.Status == WalletEntryStatus.Confirmed
                     && _db.WalletTransactions.Any(o => o.Id == r.ReversesEntryId && revenueTypes.Contains(o.EntryType)))
            .GroupBy(r => r.OwnerId!.Value)
            .Select(g => new { UserId = g.Key, Sum = g.Sum(r => r.Amount) })
            .ToListAsync();
        var result = gross.ToDictionary(x => x.UserId, x => x.Sum);
        foreach (var r in reversals)
            result[r.UserId] = result.GetValueOrDefault(r.UserId) + r.Sum;
        return result;
    }

    private async Task<Dictionary<int, int>> OrdersMapAsync(List<int> ids)
        => (await _db.Orders
                .Where(o => o.UserId != null && ids.Contains(o.UserId!.Value) && !o.IsDeleted)
                .GroupBy(o => o.UserId!.Value)
                .Select(g => new { UserId = g.Key, Count = g.Count() })
                .ToListAsync())
            .ToDictionary(x => x.UserId, x => x.Count);

    private async Task<(string? plan, string status, DateTime? end)> SubForUser(int userId, DateTime now)
    {
        var sub = await _db.Subscriptions
            .Where(s => s.UserId == userId && !s.IsDeleted)
            .OrderByDescending(s => s.EndDate ?? MaxSortableDate)
            .FirstOrDefaultAsync();
        if (sub == null) return (null, "none", null);
        var planName = await _db.PricingPlans.Where(p => p.Id == sub.PricingPlanId).Select(p => p.Name).FirstOrDefaultAsync();
        var st = (sub.Status ?? "").ToLower() switch
        {
            "trial"   => "trial",
            "refunded"=> "refunded",
            _ when sub.EndDate == null || sub.EndDate > now => "active",
            _ => "expired",
        };
        return (planName, st, sub.EndDate);
    }

    // ── GET /api/admin/users/teachers ──────────────────────────────────────

    [HttpGet("teachers")]
    public async Task<IActionResult> ListTeachers(
        [FromQuery] string? q = null,
        [FromQuery] string? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100,
        [FromQuery] string? catalog = null)
    {
        try
        {
            if (page < 1) page = 1;
            pageSize = Math.Clamp(pageSize, 1, 100);
            var query   = RoleQuery("teacher", status, q);
            // Visibilité dans le catalogue des répétiteurs : même règle que
            // /tutor-profile/search (profil activé et pas en pause).
            query = catalog switch
            {
                "visible" => query.Where(u => _db.TutorProfiles.Any(p => p.UserId == u.Id && p.IsActive && !p.IsOnVacation)),
                "hidden"  => query.Where(u => !_db.TutorProfiles.Any(p => p.UserId == u.Id && p.IsActive && !p.IsOnVacation)),
                _ => query,
            };
            var total   = await query.CountAsync();
            var users   = await query.OrderByDescending(u => u.CreatedAt)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            var ids     = users.Select(u => u.Id).ToList();
            var now     = DateTime.UtcNow;
            var onlineSince = now - OnlineWindow;

            var onlineMap  = await OnlineMapAsync(ids, onlineSince);
            var lastSeenMap = await LastSeenMapAsync(ids);
            var earningsMap = await EarningsMapAsync(ids);
            var ordersMap  = await OrdersMapAsync(ids);

            var linkedMap = await _db.TeacherStudentLinks
                .Where(l => ids.Contains(l.TeacherId) && l.Status == "accepted")
                .GroupBy(l => l.TeacherId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);

            var pendingMap = await _db.TeacherStudentLinks
                .Where(l => ids.Contains(l.TeacherId) && l.Status == "pending")
                .GroupBy(l => l.TeacherId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);

            // Étudiants qui ont demandé à ce prof (tous statuts)  total demandes reçues
            var totalRequestsMap = await _db.TeacherStudentLinks
                .Where(l => ids.Contains(l.TeacherId))
                .GroupBy(l => l.TeacherId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);

            var tutorProfiles = await _db.TutorProfiles.AsNoTracking()
                .Include(p => p.Subjects).Include(p => p.Levels).Include(p => p.Rates).Include(p => p.AvailabilitySlots)
                .Where(p => ids.Contains(p.UserId))
                .AsSplitQuery()
                .ToDictionaryAsync(p => p.UserId);

            var subsUserIds = ids;
            var subs = await _db.Subscriptions
                .Where(s => subsUserIds.Contains(s.UserId) && !s.IsDeleted)
                .OrderByDescending(s => s.EndDate ?? MaxSortableDate)
                .ToListAsync();
            var planIds  = subs.Select(s => s.PricingPlanId).Distinct().ToList();
            var planNames = await _db.PricingPlans
                .Where(p => planIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Name);

            var rows = users.Select(u =>
            {
                var sub  = subs.Where(s => s.UserId == u.Id).OrderByDescending(s => s.EndDate ?? DateTime.MaxValue).FirstOrDefault();
                var subStatus = sub == null ? "none" : ((sub.Status ?? "").ToLower() switch
                {
                    "trial"    => "trial",
                    "refunded" => "refunded",
                    _ when sub.EndDate == null || sub.EndDate > now => "active",
                    _ => "expired",
                });
                // État du profil répétiteur : none (jamais ouvert), draft (commencé,
                // pas publié), paused (publié mais en pause), visible (dans le catalogue).
                tutorProfiles.TryGetValue(u.Id, out var tp);
                var tutorState = tp == null ? "none" : !tp.IsActive ? "draft" : tp.IsOnVacation ? "paused" : "visible";
                var tutorScore = tp == null ? 0 : TutorProfileService.ComputeCompletion(tp,
                    !string.IsNullOrWhiteSpace(u.AvatarUrl) || !string.IsNullOrWhiteSpace(u.ProfileImageUrl)).Score;
                return new
                {
                    id               = u.Id,
                    firstName        = u.FirstName,
                    lastName         = u.LastName,
                    name             = $"{u.FirstName} {u.LastName}".Trim(),
                    email            = u.Email,
                    phone            = u.Phone,
                    avatarUrl        = u.AvatarUrl ?? u.ProfileImageUrl,
                    isEmailVerified  = u.IsEmailVerified,
                    isOnline         = onlineMap.ContainsKey(u.Id),
                    lastSeenAt       = lastSeenMap.GetValueOrDefault(u.Id) ?? u.LastLoginAt,
                    lastLoginAt      = u.LastLoginAt,
                    status           = u.IsDeleted ? "deleted" : u.IsActive ? "active" : "suspended",
                    createdAt        = u.CreatedAt,
                    totalRevenue     = earningsMap.GetValueOrDefault(u.Id, 0m),
                    ordersCount      = ordersMap.GetValueOrDefault(u.Id, 0),
                    tutorProfileState = tutorState,
                    tutorProfileScore = tutorScore,
                    linkedStudents   = linkedMap.GetValueOrDefault(u.Id, 0),
                    pendingStudents  = pendingMap.GetValueOrDefault(u.Id, 0),
                    totalRequests    = totalRequestsMap.GetValueOrDefault(u.Id, 0),
                    subscriptionPlan = sub != null && planNames.TryGetValue(sub.PricingPlanId, out var pn) ? pn : null,
                    subscriptionStatus = subStatus,
                    subscriptionEnd  = sub?.EndDate,
                };
            }).ToList();

            return Ok(new { Items = rows, Total = total, Page = page, PageSize = pageSize });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AdminUsers.ListTeachers failed");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // ── GET /api/admin/users/students ──────────────────────────────────────

    [HttpGet("students")]
    public async Task<IActionResult> ListStudents(
        [FromQuery] string? q = null,
        [FromQuery] string? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100)
    {
        try
        {
            if (page < 1) page = 1;
            pageSize = Math.Clamp(pageSize, 1, 100);
            var query = RoleQuery("student", status, q);
            var total = await query.CountAsync();
            var users = await query.OrderByDescending(u => u.CreatedAt)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            var ids   = users.Select(u => u.Id).ToList();
            var now   = DateTime.UtcNow;
            var onlineSince = now - OnlineWindow;

            var onlineMap   = await OnlineMapAsync(ids, onlineSince);
            var lastSeenMap = await LastSeenMapAsync(ids);
            var paidMap     = await PaidMapAsync(ids);
            var ordersMap   = await OrdersMapAsync(ids);

            var enrollData = await _db.Enrollments
                .Where(e => ids.Contains(e.UserId))
                .GroupBy(e => e.UserId)
                .Select(g => new { UserId = g.Key, Total = g.Count(), Completed = g.Count(e => e.IsCompleted) })
                .ToDictionaryAsync(x => x.UserId);

            var teacherLinks = await _db.TeacherStudentLinks
                .Where(l => ids.Contains(l.StudentId) && l.Status == "accepted")
                .Include(l => l.Teacher)
                .ToListAsync();

            var parentLinks = await _db.ParentStudentLinks
                .Where(l => ids.Contains(l.StudentId) && l.Status == "accepted")
                .Include(l => l.Parent)
                .ToListAsync();

            var instIds = users.Where(u => u.InstitutionId.HasValue)
                .Select(u => u.InstitutionId!.Value).Distinct().ToList();
            var instMap = instIds.Count > 0
                ? await _db.Institutions.Where(i => instIds.Contains(i.Id))
                    .ToDictionaryAsync(i => i.Id, i => new { i.Name, i.Type, i.City })
                : [];

            var subs = await _db.Subscriptions
                .Where(s => ids.Contains(s.UserId) && !s.IsDeleted)
                .OrderByDescending(s => s.EndDate ?? MaxSortableDate)
                .ToListAsync();
            var planIds   = subs.Select(s => s.PricingPlanId).Distinct().ToList();
            var planNames = await _db.PricingPlans
                .Where(p => planIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Name);

            var rows = users.Select(u =>
            {
                var myParent   = parentLinks.FirstOrDefault(l => l.StudentId == u.Id)?.Parent;
                var myTeachers = teacherLinks.Where(l => l.StudentId == u.Id)
                    .Select(l => $"{l.Teacher?.FirstName} {l.Teacher?.LastName}".Trim())
                    .Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
                instMap.TryGetValue(u.InstitutionId ?? 0, out var inst);
                var enroll = enrollData.GetValueOrDefault(u.Id);
                var sub    = subs.Where(s => s.UserId == u.Id).OrderByDescending(s => s.EndDate ?? DateTime.MaxValue).FirstOrDefault();
                var subStatus = sub == null ? "none" : ((sub.Status ?? "").ToLower() switch
                {
                    "trial"    => "trial",
                    "refunded" => "refunded",
                    _ when sub.EndDate == null || sub.EndDate > now => "active",
                    _ => "expired",
                });
                return new
                {
                    id                   = u.Id,
                    firstName            = u.FirstName,
                    lastName             = u.LastName,
                    name                 = $"{u.FirstName} {u.LastName}".Trim(),
                    email                = u.Email,
                    phone                = u.Phone,
                    avatarUrl            = u.AvatarUrl ?? u.ProfileImageUrl,
                    isEmailVerified      = u.IsEmailVerified,
                    isOnline             = onlineMap.ContainsKey(u.Id),
                    lastSeenAt           = lastSeenMap.GetValueOrDefault(u.Id) ?? u.LastLoginAt,
                    lastLoginAt          = u.LastLoginAt,
                    status               = u.IsDeleted ? "deleted" : u.IsActive ? "active" : "suspended",
                    createdAt            = u.CreatedAt,
                    enrollmentsCount     = enroll?.Total ?? 0,
                    completedEnrollments = enroll?.Completed ?? 0,
                    totalPaid            = paidMap.GetValueOrDefault(u.Id, 0m),
                    ordersCount          = ordersMap.GetValueOrDefault(u.Id, 0),
                    linkedTeachers       = myTeachers,
                    linkedTeachersCount  = myTeachers.Count,
                    linkedParent         = myParent == null ? null : $"{myParent.FirstName} {myParent.LastName}".Trim(),
                    linkedParentEmail    = myParent?.Email,
                    linkedParentPhone    = myParent?.Phone,
                    institutionName      = inst?.Name,
                    institutionType      = inst?.Type,
                    institutionCity      = inst?.City,
                    subscriptionPlan     = sub != null && planNames.TryGetValue(sub.PricingPlanId, out var pn) ? pn : null,
                    subscriptionStatus   = subStatus,
                    subscriptionEnd      = sub?.EndDate,
                };
            }).ToList();

            return Ok(new { Items = rows, Total = total, Page = page, PageSize = pageSize });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AdminUsers.ListStudents failed");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // ── GET /api/admin/users/parents ──────────────────────────────────────

    [HttpGet("parents")]
    public async Task<IActionResult> ListParents(
        [FromQuery] string? q = null,
        [FromQuery] string? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100)
    {
        try
        {
            if (page < 1) page = 1;
            pageSize = Math.Clamp(pageSize, 1, 100);
            var query = RoleQuery("parent", status, q);
            var total = await query.CountAsync();
            var users = await query.OrderByDescending(u => u.CreatedAt)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            var ids   = users.Select(u => u.Id).ToList();
            var now   = DateTime.UtcNow;
            var onlineSince = now - OnlineWindow;

            var onlineMap   = await OnlineMapAsync(ids, onlineSince);
            var lastSeenMap = await LastSeenMapAsync(ids);
            var paidMap     = await PaidMapAsync(ids);
            var ordersMap   = await OrdersMapAsync(ids);

            var childLinks = await _db.ParentStudentLinks
                .Where(l => ids.Contains(l.ParentId) && l.Status == "accepted")
                .Include(l => l.Student)
                .ToListAsync();

            // Inscriptions des enfants (somme par parent)
            var childIds = childLinks.Select(l => l.StudentId).Distinct().ToList();
            var childEnrolls = childIds.Count > 0
                ? (await _db.Enrollments
                    .Where(e => childIds.Contains(e.UserId))
                    .GroupBy(e => e.UserId)
                    .Select(g => new { UserId = g.Key, Count = g.Count() })
                    .ToListAsync()).ToDictionary(x => x.UserId, x => x.Count)
                : new Dictionary<int, int>();

            var subs = await _db.Subscriptions
                .Where(s => ids.Contains(s.UserId) && !s.IsDeleted)
                .OrderByDescending(s => s.EndDate ?? MaxSortableDate)
                .ToListAsync();
            var planIds   = subs.Select(s => s.PricingPlanId).Distinct().ToList();
            var planNames = await _db.PricingPlans
                .Where(p => planIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Name);

            var rows = users.Select(u =>
            {
                var myChildren = childLinks.Where(l => l.ParentId == u.Id)
                    .Select(l => new {
                        name             = $"{l.Student?.FirstName} {l.Student?.LastName}".Trim(),
                        email            = l.Student?.Email,
                        enrollmentsCount = childEnrolls.GetValueOrDefault(l.StudentId, 0),
                    }).ToList();
                var sub = subs.Where(s => s.UserId == u.Id).OrderByDescending(s => s.EndDate ?? DateTime.MaxValue).FirstOrDefault();
                var subStatus = sub == null ? "none" : ((sub.Status ?? "").ToLower() switch
                {
                    "trial"    => "trial",
                    "refunded" => "refunded",
                    _ when sub.EndDate == null || sub.EndDate > now => "active",
                    _ => "expired",
                });
                return new
                {
                    id                 = u.Id,
                    firstName          = u.FirstName,
                    lastName           = u.LastName,
                    name               = $"{u.FirstName} {u.LastName}".Trim(),
                    email              = u.Email,
                    phone              = u.Phone,
                    avatarUrl          = u.AvatarUrl ?? u.ProfileImageUrl,
                    isEmailVerified    = u.IsEmailVerified,
                    isOnline           = onlineMap.ContainsKey(u.Id),
                    lastSeenAt         = lastSeenMap.GetValueOrDefault(u.Id) ?? u.LastLoginAt,
                    lastLoginAt        = u.LastLoginAt,
                    status             = u.IsDeleted ? "deleted" : u.IsActive ? "active" : "suspended",
                    createdAt          = u.CreatedAt,
                    childrenCount      = myChildren.Count,
                    children           = myChildren,
                    childrenEnrollmentsTotal = myChildren.Sum(c => c.enrollmentsCount),
                    totalSpent         = paidMap.GetValueOrDefault(u.Id, 0m),
                    ordersCount        = ordersMap.GetValueOrDefault(u.Id, 0),
                    subscriptionPlan   = sub != null && planNames.TryGetValue(sub.PricingPlanId, out var pn) ? pn : null,
                    subscriptionStatus = subStatus,
                    subscriptionEnd    = sub?.EndDate,
                };
            }).ToList();

            return Ok(new { Items = rows, Total = total, Page = page, PageSize = pageSize });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AdminUsers.ListParents failed");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // ── GET /api/admin/users/institutions ──────────────────────────────────

    [HttpGet("institutions")]
    public async Task<IActionResult> ListInstitutions(
        [FromQuery] string? q = null,
        [FromQuery] string? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100)
    {
        try
        {
            if (page < 1) page = 1;
            pageSize = Math.Clamp(pageSize, 1, 100);
            var query = RoleQuery("institution", status, q);
            var total = await query.CountAsync();
            var users = await query.OrderByDescending(u => u.CreatedAt)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

            var instIds = users.Where(u => u.InstitutionId.HasValue)
                .Select(u => u.InstitutionId!.Value).Distinct().ToList();

            var instMap = instIds.Count > 0
                ? await _db.Institutions.AsNoTracking()
                    .Where(i => instIds.Contains(i.Id))
                    .ToDictionaryAsync(i => i.Id)
                : new Dictionary<int, Institution>();

            var activeStudentsMap = instIds.Count > 0
                ? await _db.InstitutionStudents
                    .Where(s => instIds.Contains(s.InstitutionId) && s.IsActive)
                    .GroupBy(s => s.InstitutionId)
                    .Select(g => new { InstitutionId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.InstitutionId, x => x.Count)
                : new Dictionary<int, int>();

            var totalStudentsMap = instIds.Count > 0
                ? await _db.InstitutionStudents
                    .Where(s => instIds.Contains(s.InstitutionId))
                    .GroupBy(s => s.InstitutionId)
                    .Select(g => new { InstitutionId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.InstitutionId, x => x.Count)
                : new Dictionary<int, int>();

            var groupsMap = instIds.Count > 0
                ? await _db.InstitutionStudents
                    .Where(s => instIds.Contains(s.InstitutionId) && s.GroupName != null)
                    .GroupBy(s => s.InstitutionId)
                    .Select(g => new { InstitutionId = g.Key, Count = g.Select(s => s.GroupName).Distinct().Count() })
                    .ToDictionaryAsync(x => x.InstitutionId, x => x.Count)
                : new Dictionary<int, int>();

            var ids   = users.Select(u => u.Id).ToList();
            var now   = DateTime.UtcNow;
            var onlineSince = now - OnlineWindow;

            var onlineMap   = await OnlineMapAsync(ids, onlineSince);
            var lastSeenMap = await LastSeenMapAsync(ids);
            var paidMap     = await PaidMapAsync(ids);

            var subs = await _db.Subscriptions
                .Where(s => ids.Contains(s.UserId) && !s.IsDeleted)
                .OrderByDescending(s => s.EndDate ?? MaxSortableDate)
                .ToListAsync();
            var planIds   = subs.Select(s => s.PricingPlanId).Distinct().ToList();
            var planNames = await _db.PricingPlans
                .Where(p => planIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Name);

            var rows = users.Select(u =>
            {
                Institution? inst = null;
                if (u.InstitutionId.HasValue) instMap.TryGetValue(u.InstitutionId.Value, out inst);
                var sub = subs.Where(s => s.UserId == u.Id).OrderByDescending(s => s.EndDate ?? DateTime.MaxValue).FirstOrDefault();
                var subStatus = sub == null ? "standard" : ((sub.Status ?? "").ToLower() switch
                {
                    "trial"    => "trial",
                    "refunded" => "refunded",
                    _ when sub.EndDate == null || sub.EndDate > now => "active",
                    _ => "expired",
                });
                var iid = u.InstitutionId ?? 0;
                return new
                {
                    id                 = u.Id,
                    firstName          = u.FirstName,
                    lastName           = u.LastName,
                    name               = inst?.Name ?? $"{u.FirstName} {u.LastName}".Trim(),
                    email              = u.Email,
                    phone              = inst?.Phone ?? u.Phone,
                    avatarUrl          = u.AvatarUrl ?? u.ProfileImageUrl,
                    isEmailVerified    = u.IsEmailVerified,
                    isOnline           = onlineMap.ContainsKey(u.Id),
                    lastSeenAt         = lastSeenMap.GetValueOrDefault(u.Id) ?? u.LastLoginAt,
                    lastLoginAt        = u.LastLoginAt,
                    status             = u.IsDeleted ? "deleted" : u.IsActive ? "active" : "suspended",
                    createdAt          = u.CreatedAt,
                    institutionName    = inst?.Name,
                    institutionType    = inst?.Type,
                    institutionMode    = inst == null ? null : Backend.Utils.InstitutionModes.Effective(inst.Mode, inst.Type),
                    institutionVerified = inst?.VerifiedAt != null,
                    institutionCode    = inst?.Code,
                    city               = inst?.City ?? u.City,
                    region             = inst?.Region,
                    country            = inst?.Country,
                    address            = inst?.Address,
                    studentsCount      = activeStudentsMap.GetValueOrDefault(iid, 0),
                    totalStudentsCount = totalStudentsMap.GetValueOrDefault(iid, 0),
                    groupsCount        = groupsMap.GetValueOrDefault(iid, 0),
                    totalSpent         = paidMap.GetValueOrDefault(u.Id, 0m),
                    licenseType        = sub != null && planNames.TryGetValue(sub.PricingPlanId, out var pn) ? pn : subStatus,
                    licenseStatus      = subStatus,
                    licenseExpiry      = sub?.EndDate,
                    institutionId      = u.InstitutionId,
                };
            }).ToList();

            return Ok(new { Items = rows, Total = total, Page = page, PageSize = pageSize });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AdminUsers.ListInstitutions failed");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // ── GET /api/admin/users/{id} ───────────────────────────────────────────

    [HttpGet("{id:entityref}")]
    public async Task<IActionResult> GetOne([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Utilisateur introuvable" });

        var now = DateTime.UtcNow;
        var agg = (await AggregateAsync(new List<User> { user }, now)).First();
        return Ok(ToRow(agg, now));
    }

    // ── POST /api/admin/users ───────────────────────────────────────────────

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] AdminCreateUserRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Email))
            return BadRequest(new { error = "L'email est requis" });

        var email = req.Email.Trim().ToLowerInvariant();
        if (await _db.Users.AnyAsync(u => u.Email.ToLower() == email))
            return Conflict(new { error = "Cet email est déjà utilisé" });

        var role = (req.Role ?? "student").ToLowerInvariant();
        if (!AllowedRoles.Contains(role))
            return BadRequest(new { error = "Rôle invalide" });

        // Sans mot de passe fourni, on en génère un que personne ne connaît :
        // l'utilisateur passe obligatoirement par le lien d'invitation.
        var password = string.IsNullOrWhiteSpace(req.Password)
            ? Guid.NewGuid().ToString("N") + "!Aa1"
            : req.Password;

        var user = new User
        {
            Email = email,
            PasswordHash = BC.HashPassword(password),
            FirstName = req.FirstName?.Trim(),
            LastName = req.LastName?.Trim(),
            Phone = string.IsNullOrWhiteSpace(req.Phone) ? null : req.Phone.Trim(),
            Role = role,
            IsActive = true,
            IsEmailVerified = false,
            CreatedAt = DateTime.UtcNow,
        };

        _db.Users.Add(user);
        await _db.SaveChangesAsync();

        if (req.SendInvite)
        {
            var token = Guid.NewGuid().ToString("N");
            _db.PasswordResetTokens.Add(new PasswordResetToken
            {
                UserId = user.Id,
                Token = token,
                ExpiresAt = DateTime.UtcNow.AddDays(7),
            });
            await _db.SaveChangesAsync();
            try
            {
                await _email.SendPasswordResetAsync(user.Email, user.FirstName ?? "", token, user.Locale);
            }
            catch (Exception ex)
            {
                // Le compte existe : un échec d'email ne doit pas annuler la création.
                _logger.LogWarning(ex, "Invitation email failed for {Email}", user.Email);
            }
        }

        _logger.LogInformation("Admin {AdminId} created user {UserId}", CurrentAdminId(), user.Id);
        await this.AuditAsync(_audit, AdminAuditActions.UserCreated, "User", user.Id, Label(user),
            after: new { user.Email, user.Role, invite = req.SendInvite });

        var now = DateTime.UtcNow;
        var agg = (await AggregateAsync(new List<User> { user }, now)).First();
        return CreatedAtAction(nameof(GetOne), new { id = user.Id }, ToRow(agg, now));
    }

    // ── PUT /api/admin/users/{id} ───────────────────────────────────────────

    [HttpPut("{id:entityref}")]
    public async Task<IActionResult> Update([FromRoute(Name = "id")] string idRef, [FromBody] AdminUpdateUserRequest req)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Utilisateur introuvable" });
        if (SuperAdminRequiredFor(user) is { } superAdminOnly) return superAdminOnly;

        // Lot 9.7a (18.1) : cette route ne change plus ni le rôle ni le
        // statut. Elle le faisait sans motif, sans garde-fou, sans révoquer
        // les sessions ni invalider le cache d'état du compte : un compte
        // « suspendu » par ce biais gardait jusqu'à 30 s d'accès et son
        // jeton, un rôle retiré restait dans le jeton jusqu'à son expiration.
        // Rôle et statut passent par PUT {id}/role, POST {id}/suspend et
        // POST {id}/reactivate, qui portent ces garde-fous et le journal.
        if (!string.IsNullOrWhiteSpace(req.Role) && !string.Equals(req.Role, user.Role, StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { code = "use_role_endpoint", error = "Le rôle se change par l'action « Changer le rôle », avec un motif." });
        if (!string.IsNullOrWhiteSpace(req.Status) && req.Status != ResolveStatus(user))
            return BadRequest(new { code = "use_status_endpoint", error = "Le statut se change par les actions « Suspendre » ou « Réactiver », avec un motif." });

        var before = new { user.FirstName, user.LastName, user.Email, user.Phone };
        if (req.FirstName != null) user.FirstName = req.FirstName.Trim();
        if (req.LastName != null) user.LastName = req.LastName.Trim();
        if (req.Phone != null) user.Phone = string.IsNullOrWhiteSpace(req.Phone) ? null : req.Phone.Trim();

        if (!string.IsNullOrWhiteSpace(req.Email))
        {
            var email = req.Email.Trim().ToLowerInvariant();
            if (email != user.Email.ToLowerInvariant() &&
                await _db.Users.AnyAsync(u => u.Id != id && u.Email.ToLower() == email))
                return Conflict(new { error = "Cet email est déjà utilisé" });
            user.Email = email;
        }

        user.UpdatedAt = DateTime.UtcNow;
        this.AuditAdd(_audit, AdminAuditActions.UserUpdated, "User", user.Id, Label(user),
            before, new { user.FirstName, user.LastName, user.Email, user.Phone });
        await _db.SaveChangesAsync();

        var now = DateTime.UtcNow;
        var agg = (await AggregateAsync(new List<User> { user }, now)).First();
        return Ok(ToRow(agg, now));
    }

    // ── PUT /api/admin/users/{id}/role ──────────────────────────────────────

    [HttpPut("{id:entityref}/role")]
    public async Task<IActionResult> SetRole([FromRoute(Name = "id")] string idRef, [FromBody] AdminSetRoleRequest req)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Utilisateur introuvable" });
        if (SuperAdminRequiredFor(user) is { } superAdminOnly) return superAdminOnly;

        var role = (req.Role ?? "").ToLowerInvariant();
        if (!AllowedRoles.Contains(role)) return BadRequest(new { error = "Rôle invalide" });
        if (!HasReason(req.Reason)) return ReasonRequired();

        var previousRole = (user.Role ?? "").ToLowerInvariant();
        if (previousRole == role)
            return BadRequest(new { code = "same_role", error = "Ce compte a déjà ce rôle." });

        // Garde-fou : ne pas se retirer soi-même les droits admin.
        if (user.Id == CurrentAdminId() && role != "admin")
            return BadRequest(new { error = "Vous ne pouvez pas retirer votre propre rôle admin" });
        if (role != "admin" && await IsLastActiveAdminAsync(user)) return LastAdminRefused();

        user.Role = role;
        user.UpdatedAt = DateTime.UtcNow;

        // Lot 9.7a (18.1) : le rôle est porté par le jeton. Les sessions sont
        // révoquées et le cache d'état invalidé : la requête suivante du
        // compte est refusée (rôle du jeton différent de la base, voir
        // AccountStatusMiddleware) et il se reconnecte avec son nouveau rôle.
        var revoked = await RevokeAllSessionsAsync(id);
        this.AuditAdd(_audit, AdminAuditActions.UserRoleChanged, "User", user.Id, Label(user),
            new { role = previousRole }, new { role, revokedSessions = revoked }, req.Reason);
        await _db.SaveChangesAsync();
        InvalidateAccountStatus(id);

        _logger.LogInformation("Admin {AdminId} set role of {UserId} to {Role}", CurrentAdminId(), id, role);
        return Ok(new { message = "Rôle mis à jour", role, revokedSessions = revoked });
    }

    // ── Suspension / réactivation ───────────────────────────────────────────

    [HttpPost("{id:entityref}/suspend")]
    public async Task<IActionResult> Suspend([FromRoute(Name = "id")] string idRef, [FromBody] AdminSuspendRequest? req = null)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Utilisateur introuvable" });
        if (SuperAdminRequiredFor(user) is { } superAdminOnly) return superAdminOnly;
        if (user.Id == CurrentAdminId())
            return BadRequest(new { error = "Vous ne pouvez pas suspendre votre propre compte" });
        if (!HasReason(req?.Reason)) return ReasonRequired();
        if (!user.IsActive)
            return Conflict(new { code = "already_suspended", error = "Ce compte est déjà suspendu." });
        if (await IsLastActiveAdminAsync(user)) return LastAdminRefused();

        user.IsActive = false;
        user.UpdatedAt = DateTime.UtcNow;

        // Un compte suspendu ne doit plus avoir de session ouverte.
        var revoked = await RevokeAllSessionsAsync(id);
        this.AuditAdd(_audit, AdminAuditActions.UserSuspended, "User", user.Id, Label(user),
            new { status = "active" }, new { status = "suspended", revokedSessions = revoked }, req!.Reason);
        await _db.SaveChangesAsync();

        InvalidateAccountStatus(id);

        _logger.LogInformation("Admin {AdminId} suspended user {UserId}. Reason: {Reason}",
            CurrentAdminId(), id, req?.Reason ?? "");
        return Ok(new { message = "Compte suspendu" });
    }

    [HttpPost("{id:entityref}/reactivate")]
    public async Task<IActionResult> Reactivate([FromRoute(Name = "id")] string idRef, [FromBody] AdminReasonRequest? req = null)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        // Module 19 : un filtre de requête global exclut les comptes
        // soft-deleted de toute requête EF. Sans IgnoreQueryFilters, cette
        // lecture ne trouvait jamais le compte qu'elle est précisément censée
        // restaurer, et la réactivation renvoyait 404 à vie.
        var user = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Utilisateur introuvable" });
        if (SuperAdminRequiredFor(user) is { } superAdminOnly) return superAdminOnly;
        if (user.IsActive && !user.IsDeleted)
            return Conflict(new { code = "already_active", error = "Ce compte est déjà actif." });

        var before = ResolveStatus(user);
        user.IsActive = true;
        user.IsDeleted = false;
        user.UpdatedAt = DateTime.UtcNow;
        this.AuditAdd(_audit, AdminAuditActions.UserReactivated, "User", user.Id, Label(user),
            new { status = before }, new { status = "active" }, req?.Reason);
        await _db.SaveChangesAsync();
        InvalidateAccountStatus(id);
        return Ok(new { message = "Compte réactivé" });
    }

    // ── Suppression ─────────────────────────────────────────────────────────

    /// <summary>
    /// Suivi 17.14 : un compte qui porte le portefeuille de son institution ne
    /// se supprime pas (ni douce ni définitive) ; changer d'abord le titulaire
    /// (POST /api/admin/institutions/{id}/wallet/holder).
    /// </summary>
    private async Task<IActionResult?> WalletHolderBlockAsync(int userId)
    {
        try
        {
            await InstitutionWalletHolderService.EnsureNotWalletHolderAsync(_db, userId);
            return null;
        }
        catch (WalletHolderDeletionBlockedException ex)
        {
            return Conflict(new { code = "wallet_holder", error = ex.Message });
        }
    }

    /// <summary>Suppression douce : le compte reste en base, restaurable.</summary>
    [HttpDelete("{id:entityref}")]
    public async Task<IActionResult> SoftDelete([FromRoute(Name = "id")] string idRef, [FromQuery] string? reason = null)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Utilisateur introuvable" });
        if (SuperAdminRequiredFor(user) is { } superAdminOnly) return superAdminOnly;
        if (user.Id == CurrentAdminId())
            return BadRequest(new { error = "Vous ne pouvez pas supprimer votre propre compte" });
        if (!HasReason(reason)) return ReasonRequired();
        if (await IsLastActiveAdminAsync(user)) return LastAdminRefused();
        if (await WalletHolderBlockAsync(id) is { } blocked) return blocked;

        var before = ResolveStatus(user);
        user.IsDeleted = true;
        user.IsActive = false;
        user.DeletedByUserId = CurrentAdminId();
        user.UpdatedAt = DateTime.UtcNow;

        await RevokeAllSessionsAsync(id);
        this.AuditAdd(_audit, AdminAuditActions.UserSoftDeleted, "User", user.Id, Label(user),
            new { status = before }, new { status = "deleted" }, reason);
        await _db.SaveChangesAsync();

        InvalidateAccountStatus(id);

        _logger.LogInformation("Admin {AdminId} soft-deleted user {UserId}", CurrentAdminId(), id);
        return Ok(new { message = "Compte supprimé" });
    }

    /// <summary>Suppression définitive : purge les données liées puis le compte.</summary>
    [HttpDelete("{id:entityref}/hard")]
    public async Task<IActionResult> HardDelete([FromRoute(Name = "id")] string idRef, [FromQuery] string? reason = null)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        // Même cause que Reactivate (Module 19) : un compte déjà soft-deleted
        // était invisible ici, donc impossible à supprimer définitivement, y
        // compris face à une demande d'effacement.
        var user = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Utilisateur introuvable" });
        if (SuperAdminRequiredFor(user) is { } superAdminOnly) return superAdminOnly;
        if (user.Id == CurrentAdminId())
            return BadRequest(new { error = "Vous ne pouvez pas supprimer votre propre compte" });
        if (!HasReason(reason)) return ReasonRequired();
        if (await IsLastActiveAdminAsync(user)) return LastAdminRefused();
        if (await WalletHolderBlockAsync(id) is { } blocked) return blocked;

        var label = Label(user);
        var snapshot = new { user.Email, user.Role, status = ResolveStatus(user), user.CreatedAt };
        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            _db.UserSessions.RemoveRange(_db.UserSessions.Where(s => s.UserId == id));
            _db.RefreshTokens.RemoveRange(_db.RefreshTokens.Where(t => t.UserId == id));
            _db.PasswordResetTokens.RemoveRange(_db.PasswordResetTokens.Where(t => t.UserId == id));

            // Les paiements et commandes sont conservés pour la comptabilité :
            // on les détache du compte plutôt que de les effacer.
            foreach (var p in _db.Payments.Where(p => p.UserId == id)) p.UserId = null;
            foreach (var o in _db.Orders.Where(o => o.UserId == id)) o.UserId = null;

            _db.Users.Remove(user);
            // Même transaction : la ligne du journal survit au compte supprimé.
            this.AuditAdd(_audit, AdminAuditActions.UserHardDeleted, "User", id, label, snapshot, null, reason);
            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            InvalidateAccountStatus(id);

            _logger.LogWarning("Admin {AdminId} hard-deleted user {UserId}", CurrentAdminId(), id);
            return Ok(new { message = "Compte supprimé définitivement" });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "Hard delete failed for user {UserId}", id);
            return StatusCode(500, new { error = "La suppression définitive a échoué" });
        }
    }

    // ── Email / mot de passe ────────────────────────────────────────────────

    [HttpPost("{id:entityref}/verify-email")]
    public async Task<IActionResult> VerifyEmail([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Utilisateur introuvable" });

        user.IsEmailVerified = true;
        user.VerifiedAt = DateTime.UtcNow;
        user.VerificationCode = null;
        user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { message = "Email marqué comme vérifié" });
    }

    /// <summary>Envoie un lien de réinitialisation ; l'admin ne voit jamais le mot de passe.</summary>
    [HttpPost("{id:entityref}/reset-password")]
    public async Task<IActionResult> ResetPassword([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Utilisateur introuvable" });
        if (SuperAdminRequiredFor(user) is { } superAdminOnly) return superAdminOnly;

        var token = Guid.NewGuid().ToString("N");
        _db.PasswordResetTokens.Add(new PasswordResetToken
        {
            UserId = user.Id,
            Token = token,
            ExpiresAt = DateTime.UtcNow.AddHours(24),
        });
        await _db.SaveChangesAsync();

        try
        {
            await _email.SendPasswordResetAsync(user.Email, user.FirstName ?? "", token, user.Locale);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Password reset email failed for {UserId}", id);
            return StatusCode(502, new { error = "Le lien a été créé mais l'email n'a pas pu être envoyé" });
        }

        return Ok(new { message = "Lien de réinitialisation envoyé" });
    }

    // ── Sessions ────────────────────────────────────────────────────────────

    [HttpGet("{id:entityref}/sessions")]
    public async Task<IActionResult> Sessions([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var onlineSince = DateTime.UtcNow - OnlineWindow;
        var sessions = await _db.UserSessions
            .AsNoTracking()
            .Where(s => s.UserId == id)
            .OrderByDescending(s => s.LastActivityAt)
            .Take(50)
            .ToListAsync();

        var dtos = sessions.Select(s =>
        {
            var (city, country) = SplitLocation(s.Location);
            return new AdminUserSessionDto
            {
                Id = s.Id,
                Device = s.DeviceName ?? s.DeviceType,
                Browser = s.UserAgent,
                Ip = s.IpAddress,
                City = city,
                Country = country,
                CreatedAt = s.CreatedAt,
                LastSeenAt = s.LastActivityAt,
                IsActive  = s.IsActive && s.LastActivityAt >= onlineSince,
                IsCurrent = s.IsActive && s.LastActivityAt >= onlineSince,
            };
        }).ToList();

        return Ok(dtos);
    }

    /// <summary>Déconnexion forcée : révoque sessions et refresh tokens.</summary>
    [HttpDelete("{id:entityref}/sessions")]
    public async Task<IActionResult> RevokeSessions([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var target = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
        if (target == null)
            return NotFound(new { error = "Utilisateur introuvable" });
        if (SuperAdminRequiredFor(target) is { } superAdminOnly) return superAdminOnly;

        var count = await RevokeAllSessionsAsync(id);
        this.AuditAdd(_audit, AdminAuditActions.UserSessionsRevoked, "User", id, after: new { revoked = count });
        await _db.SaveChangesAsync();

        _logger.LogInformation("Admin {AdminId} revoked {Count} session(s) of user {UserId}",
            CurrentAdminId(), count, id);
        return Ok(new { message = "Sessions révoquées", revoked = count });
    }

    private async Task<int> RevokeAllSessionsAsync(int userId)
    {
        var now = DateTime.UtcNow;

        var sessions = await _db.UserSessions.Where(s => s.UserId == userId && s.IsActive).ToListAsync();
        foreach (var s in sessions) { s.IsActive = false; s.ExpiresAt = now; }

        var tokens = await _db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ToListAsync();
        foreach (var t in tokens) t.RevokedAt = now;

        return sessions.Count;
    }

    // ── Paiements ───────────────────────────────────────────────────────────

    [HttpGet("{id:entityref}/payments")]
    public async Task<IActionResult> Payments([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var payments = await _db.Payments
            .AsNoTracking()
            .Where(p => p.UserId == id)
            .OrderByDescending(p => p.CreatedAt)
            .Take(100)
            .Select(p => new AdminUserPaymentDto
            {
                Id = p.Id,
                Reference = p.TransactionId ?? p.NotchpayReference,
                Amount = p.Amount,
                Currency = p.Currency,
                Method = p.PaymentMethod ?? p.Operator,
                Status = p.Status,
                PlanName = p.Description,
                PaidAt = p.CompletedAt ?? p.ProcessedAt,
                CreatedAt = p.CreatedAt,
            })
            .ToListAsync();

        return Ok(payments);
    }

    // ── Achats ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Achats du compte, article par article (19/12/2026) : chaque commande, payée ou non, avec
    /// le titre exact et le numéro de fiche de chaque épreuve ou formation, même si la fiche a
    /// été supprimée depuis, et si le compte y a accès aujourd'hui. L'onglet Paiements ne montrait
    /// qu'un libellé de paiement, sans dire quelle épreuve avait été achetée.
    /// </summary>
    [HttpGet("{id:entityref}/purchases")]
    public async Task<IActionResult> Purchases([FromRoute(Name = "id")] string idRef)
    {
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();

        var orders = await _db.Orders.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.UserId == id && !o.IsDeleted)
            .OrderByDescending(o => o.CreatedAt)
            .Take(200)
            .Select(o => new
            {
                id = o.Id,
                orderNumber = o.OrderNumber,
                status = o.Status.ToLower(),
                totalAmount = o.TotalAmount,
                paymentMethod = o.PaymentMethod,
                createdAt = o.CreatedAt,
                completedAt = o.CompletedDate,
                paymentStatus = o.Payments.OrderByDescending(p => p.CreatedAt).Select(p => p.Status).FirstOrDefault(),
                paymentError = o.Payments.OrderByDescending(p => p.CreatedAt).Select(p => p.ErrorMessage).FirstOrDefault(),
                items = o.Items.Select(i => new { i.Id, i.SubjectId, i.CourseId, i.Title, i.PriceAtPurchase }).ToList(),
            })
            .ToListAsync();

        var subjectIds = orders.SelectMany(o => o.items).Where(i => i.CourseId == null && i.SubjectId != null)
            .Select(i => i.SubjectId!.Value).Distinct().ToList();
        var courseIds = orders.SelectMany(o => o.items).Where(i => i.CourseId != null)
            .Select(i => i.CourseId!.Value).Distinct().ToList();
        var subjects = await _db.Subjects.IgnoreQueryFilters().AsNoTracking()
            .Where(s => subjectIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Title, s.IsDeleted, s.IsPublished, s.Category, s.Level })
            .ToDictionaryAsync(s => s.Id);
        var courses = await _db.Courses.IgnoreQueryFilters().AsNoTracking()
            .Where(c => courseIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Title })
            .ToDictionaryAsync(c => c.Id);
        // Accès réel aujourd'hui : une commande payée (ou un accès remis) sur la fiche.
        var ownedSubjects = (await _db.OrderItems.AsNoTracking()
            .Where(oi => oi.SubjectId != null && subjectIds.Contains(oi.SubjectId.Value)
                && oi.Order.UserId == id && PaidOrderStatus.All.Contains(oi.Order.Status.ToLower()))
            .Select(oi => oi.SubjectId!.Value).Distinct().ToListAsync()).ToHashSet();

        var data = orders.Select(o => new
        {
            o.id, o.orderNumber, o.status, paid = PaidOrderStatus.IsPaid(o.status), o.totalAmount, o.paymentMethod,
            o.createdAt, o.completedAt, o.paymentStatus, o.paymentError,
            items = o.items.Select(i =>
            {
                var isCourse = i.CourseId != null;
                var s = !isCourse && i.SubjectId is { } sid && subjects.TryGetValue(sid, out var fs) ? fs : null;
                var c = isCourse && courses.TryGetValue(i.CourseId!.Value, out var fc) ? fc : null;
                return new
                {
                    id = i.Id,
                    subjectId = isCourse ? null : i.SubjectId,
                    courseId = i.CourseId,
                    kind = isCourse ? "formation" : "contenu",
                    category = s?.Category,
                    level = s?.Level,
                    title = (isCourse ? c?.Title : s?.Title) ?? i.Title,
                    price = i.PriceAtPurchase,
                    subjectDeleted = s?.IsDeleted ?? false,
                    subjectPublished = s?.IsPublished ?? false,
                    hasAccess = !isCourse && i.SubjectId is { } sid2 && ownedSubjects.Contains(sid2),
                };
            }).ToList(),
        }).ToList();

        return Ok(new { success = true, data });
    }

    // ── Activité ────────────────────────────────────────────────────────────

    /// <summary>Journal condensé : connexions, commandes, paiements.</summary>
    [HttpGet("{id:entityref}/activity")]
    public async Task<IActionResult> Activity([FromRoute(Name = "id")] string idRef, [FromQuery] int limit = 50)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        limit = Math.Clamp(limit, 1, 200);
        var events = new List<AdminUserActivityDto>();

        var sessions = await _db.UserSessions.AsNoTracking()
            .Where(s => s.UserId == id)
            .OrderByDescending(s => s.CreatedAt).Take(limit)
            .Select(s => new { s.Id, s.CreatedAt, s.DeviceName, s.DeviceType, s.IpAddress })
            .ToListAsync();

        events.AddRange(sessions.Select(s => new AdminUserActivityDto
        {
            Id = $"session-{s.Id}",
            Type = "login",
            Label = $"Connexion depuis {s.DeviceName ?? s.DeviceType ?? "un appareil inconnu"}"
                  + (s.IpAddress != null ? $" ({s.IpAddress})" : ""),
            At = s.CreatedAt,
        }));

        var orders = await _db.Orders.AsNoTracking()
            .Where(o => o.UserId == id && !o.IsDeleted)
            .OrderByDescending(o => o.CreatedAt).Take(limit)
            .Select(o => new { o.Id, o.OrderNumber, o.TotalAmount, o.Status, o.CreatedAt })
            .ToListAsync();

        events.AddRange(orders.Select(o => new AdminUserActivityDto
        {
            Id = $"order-{o.Id}",
            Type = "order",
            Label = $"Commande {o.OrderNumber}  {o.TotalAmount:N0} XAF ({o.Status})",
            At = o.CreatedAt,
        }));

        var payments = await _db.Payments.AsNoTracking()
            .Where(p => p.UserId == id)
            .OrderByDescending(p => p.CreatedAt).Take(limit)
            .Select(p => new { p.Id, p.Amount, p.Currency, p.Status, p.CreatedAt })
            .ToListAsync();

        events.AddRange(payments.Select(p => new AdminUserActivityDto
        {
            Id = $"payment-{p.Id}",
            Type = "payment",
            Label = $"Paiement {p.Amount:N0} {p.Currency}  {p.Status}",
            At = p.CreatedAt,
        }));

        return Ok(events.OrderByDescending(e => e.At).Take(limit).ToList());
    }

    // ── Octroi manuel d'abonnement ──────────────────────────────────────────

    /// <summary>
    /// Accorde un abonnement sans passage par le paiement en ligne
    /// (encaissement Mobile Money hors plateforme, geste commercial).
    /// </summary>
    [HttpPost("{id:entityref}/grant-subscription")]
    public async Task<IActionResult> GrantSubscription([FromRoute(Name = "id")] string idRef, [FromBody] AdminGrantSubscriptionRequest req)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs) ; comptes supprimés compris, chaque action garde sa règle.
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        // Lot 9.7b : l'octroi passe par le service unique des plans
        // (PlanCatalogService.GrantAsync) : plan explicite du public du compte,
        // version publiée, un seul abonnement en vigueur. Plus de plan « le
        // moins cher par défaut » ni de nom recopié pour résoudre un quota.
        if (req.PlanId is not int planId)
            return BadRequest(new { error = "Choisissez le plan à accorder." });
        if (string.IsNullOrWhiteSpace(req.Note) || req.Note.Trim().Length < 3)
            return BadRequest(new { error = "Motif obligatoire." });

        var entitlements = new Backend.Services.Entitlements.EntitlementService(_db, _cache);
        var plans = new Backend.Services.Entitlements.PlanCatalogService(_db, entitlements);
        try
        {
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
            var sub = await plans.GrantAsync(new Backend.Services.Entitlements.GrantPlanRequest
            {
                UserId = id,
                PlanId = planId,
                BillingPeriod = req.BillingPeriod,
                Months = Math.Clamp(req.Months, 1, 36),
                Reason = req.Note,
            });
            this.AuditAdd(_audit, AdminAuditActions.UserSubscriptionGranted, "User", id, user == null ? null : Label(user),
                after: new { plan = sub.PlanName, months = req.Months, sub.BillingPeriod, sub.EndDate }, reason: req.Note);
            await _db.SaveChangesAsync();
            entitlements.Invalidate();

            _logger.LogInformation("Admin {AdminId} granted plan {PlanId} ({Months} month(s)) to user {UserId}",
                CurrentAdminId(), planId, req.Months, id);
            return Ok(new { message = $"Plan {sub.PlanName} accordé jusqu'au {sub.EndDate:dd/MM/yyyy}" });
        }
        catch (Backend.Services.Entitlements.PlanServiceException ex)
        {
            return StatusCode(ex.StatusCode, new { error = ex.Message });
        }
    }
}
