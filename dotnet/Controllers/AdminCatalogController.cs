using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Services;

namespace Backend.Controllers;

/// <summary>
/// Catalogue de l'administration (lot 9.7a, suivi 18.1) : remplace l'ancien
/// GET /api/admin/subjects, qui ignorait le statut demandé, plafonnait à 100
/// lignes et ne renvoyait ni type, ni niveau, ni téléchargements.
///
///   GET    /api/admin/catalog                       liste filtrée et paginée (≤ 100)
///   PUT    /api/admin/catalog/{id}                  modification partielle (un champ absent n'est jamais effacé)
///   GET    /api/admin/catalog/{id}/removal-impact   acheteurs remboursés si on supprime
///   DELETE /api/admin/catalog/{id}?reason=          suppression avec remboursement des acheteurs
///   GET    /api/admin/catalog/{id}/buyers           acheteurs payés de la fiche
///   POST   /api/admin/catalog/{id}/transfer-buyers  remet leur accès sur une autre fiche (épreuve remise en ligne)
///   POST   /api/admin/catalog/{id}/grant            donne l'accès à un compte (paiement reçu mais accès absent)
///   POST   /api/admin/catalog/{id}/notify-buyers    prévient les acheteurs que le document est de nouveau lisible
///
/// Les formations (Course) restent servies par /api/admin/courses.
/// </summary>
[ApiController]
[Route("api/admin/catalog")]
[Authorize(Policy = "AdminOnly")]
[Produces("application/json")]
public class AdminCatalogController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ICatalogRemovalService _removal;
    private readonly IAdminAuditService _audit;
    private readonly INtfyService _ntfy;

    public AdminCatalogController(ApplicationDbContext db, ICatalogRemovalService removal, IAdminAuditService audit, INtfyService ntfy)
    {
        _db = db;
        _removal = removal;
        _audit = audit;
        _ntfy = ntfy;
    }

    public sealed class CatalogUpdateRequest
    {
        public string? Title { get; set; }
        public string? Description { get; set; }
        public string? Category { get; set; }
        /// <summary>Subject.Level : niveaux de classe ciblés (ciblage WinAI). Chaîne vide = effacer volontairement.</summary>
        public string? SubjectLevel { get; set; }
        public decimal? Price { get; set; }
        public bool? IsPublished { get; set; }
        /// <summary>Examen de l'épreuve (BEPC, Probatoire, BAC…). Chaîne vide = aucun examen (19/12/2026 :
        /// une épreuve sans examen ne s'affiche plus « BEPC », elle montre sa classe).</summary>
        public string? ExamType { get; set; }
        /// <summary>Classe de l'épreuve (Exam.Level), ex. « Terminale C ».</summary>
        public string? ExamLevel { get; set; }
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? q,
        [FromQuery] string? type,
        [FromQuery] string? status = "published",
        [FromQuery] string? level = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 24)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.Subjects.AsNoTracking().Where(s => !s.IsDeleted);
        query = (status ?? "published") switch
        {
            "published" => query.Where(s => s.IsPublished),
            "pending" or "draft" => query.Where(s => !s.IsPublished),
            _ => query,
        };

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLower();
            query = query.Where(s => s.Title.ToLower().Contains(term) || (s.Category != null && s.Category.ToLower().Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(level))
        {
            var lv = level.Trim().ToLower();
            query = query.Where(s => (s.Level != null && s.Level.ToLower().Contains(lv))
                || _db.Exams.Any(e => e.SubjectId == s.Id && e.Level != null && e.Level.ToLower() == lv));
        }

        var exams = _db.Exams;
        var contents = _db.Set<CourseContent>();
        query = (type ?? "all") switch
        {
            "epreuve" => query.Where(s => exams.Any(e => e.SubjectId == s.Id)),
            "video" => query.Where(s => !exams.Any(e => e.SubjectId == s.Id) && contents.Any(c => c.SubjectId == s.Id && c.VideoUrl != null)),
            "livre" => query.Where(s => !exams.Any(e => e.SubjectId == s.Id)
                && !contents.Any(c => c.SubjectId == s.Id && c.VideoUrl != null)
                && contents.Any(c => c.SubjectId == s.Id && c.DocumentUrl != null)),
            _ => query,
        };

        var total = await query.CountAsync();
        var rows = await query
            .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(s => new
            {
                s.Id,
                s.Title,
                s.Description,
                s.Category,
                SubjectLevel = s.Level,
                s.Price,
                s.IsPublished,
                s.ThumbnailUrl,
                s.CreatedAt,
                s.UpdatedAt,
                s.AuthorUserId,
                AuthorName = s.Author != null ? (s.Author.FirstName + " " + s.Author.LastName).Trim() : null,
                HasExam = exams.Any(e => e.SubjectId == s.Id),
                HasVideo = contents.Any(c => c.SubjectId == s.Id && c.VideoUrl != null),
                HasDocument = contents.Any(c => c.SubjectId == s.Id && c.DocumentUrl != null),
                ExamLevel = exams.Where(e => e.SubjectId == s.Id).Select(e => e.Level).FirstOrDefault(),
                ExamType = exams.Where(e => e.SubjectId == s.Id).Select(e => e.ExamType).FirstOrDefault(),
                Downloads = _db.DownloadHistories.Count(d => d.SubjectId == s.Id),
                Buyers = _db.OrderItems.Where(oi => oi.SubjectId == s.Id && oi.Order.UserId != null
                        && PaidOrderStatus.All.Contains(oi.Order.Status.ToLower()))
                    .Select(oi => oi.Order.UserId).Distinct().Count(),
            })
            .ToListAsync();

        var items = rows.Select(r => new
        {
            id = r.Id,
            title = r.Title,
            description = r.Description,
            category = r.Category,
            type = r.HasExam ? "epreuve" : r.HasVideo ? "video" : r.HasDocument ? "livre" : "autre",
            examType = r.ExamType,
            examLevel = r.ExamLevel,
            subjectLevel = r.SubjectLevel,
            price = r.Price,
            isFree = r.Price <= 0,
            isPublished = r.IsPublished,
            thumbnailUrl = r.ThumbnailUrl,
            downloads = r.Downloads,
            buyers = r.Buyers,
            authorId = r.AuthorUserId,
            authorName = string.IsNullOrWhiteSpace(r.AuthorName) ? null : r.AuthorName,
            createdAt = r.CreatedAt,
            updatedAt = r.UpdatedAt,
        }).ToList();

        return Ok(new { success = true, data = new { items, total, page, pageSize } });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] CatalogUpdateRequest request)
    {
        var subject = await _db.Subjects.FirstOrDefaultAsync(s => s.Id == id && !s.IsDeleted);
        if (subject == null) return NotFound(new { success = false, error = "Contenu introuvable." });

        if (request.Title != null && string.IsNullOrWhiteSpace(request.Title))
            return BadRequest(new { success = false, error = "Le titre ne peut pas être vide." });
        if (request.Price is < 0)
            return BadRequest(new { success = false, error = "Le prix ne peut pas être négatif." });

        var before = new { subject.Title, subject.Category, subjectLevel = subject.Level, subject.Price, subject.IsPublished };

        // Modification partielle : seul un champ envoyé change. L'ancien
        // écran envoyait « level: '' » et effaçait Subject.Level à chaque
        // enregistrement, via PUT /api/subjects/{id} qui écrase tout.
        if (request.Title != null) subject.Title = Backend.Utils.ContentTitles.Clean(request.Title);
        if (request.Description != null) subject.Description = request.Description.Trim();
        if (request.Category != null) subject.Category = string.IsNullOrWhiteSpace(request.Category) ? null : request.Category.Trim();
        if (request.SubjectLevel != null) subject.Level = string.IsNullOrWhiteSpace(request.SubjectLevel) ? null : request.SubjectLevel.Trim();
        if (request.Price.HasValue) subject.Price = decimal.Round(request.Price.Value, 0, MidpointRounding.AwayFromZero);
        if (request.IsPublished.HasValue) subject.IsPublished = request.IsPublished.Value;
        if (request.ExamType != null || request.ExamLevel != null)
        {
            var exams = await _db.Exams.Where(e => e.SubjectId == subject.Id && !e.IsDeleted).ToListAsync();
            foreach (var exam in exams)
            {
                if (request.ExamType != null) exam.ExamType = request.ExamType.Trim();
                if (request.ExamLevel != null) exam.Level = string.IsNullOrWhiteSpace(request.ExamLevel) ? null : request.ExamLevel.Trim();
            }
        }
        subject.UpdatedAt = DateTime.UtcNow;

        this.AuditAdd(_audit, AdminAuditActions.CatalogItemUpdated, "Subject", subject.Id, subject.Title, before,
            new { subject.Title, subject.Category, subjectLevel = subject.Level, subject.Price, subject.IsPublished, request.ExamType, request.ExamLevel });
        await _db.SaveChangesAsync();

        return Ok(new
        {
            success = true,
            data = new { id = subject.Id, title = subject.Title, category = subject.Category, subjectLevel = subject.Level, price = subject.Price, isPublished = subject.IsPublished },
        });
    }

    [HttpGet("{id:int}/removal-impact")]
    public async Task<IActionResult> RemovalImpact(int id)
    {
        if (!await _db.Subjects.AnyAsync(s => s.Id == id && !s.IsDeleted))
            return NotFound(new { success = false, error = "Contenu introuvable." });
        var impact = await _removal.GetImpactAsync(id);
        return Ok(new { success = true, data = new { buyers = impact.Buyers, totalRefundXaf = impact.TotalRefundXaf } });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, [FromQuery] string? reason = null)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < AdminUsersController.MinReasonLength)
            return BadRequest(new { success = false, code = "reason_required", error = $"Un motif d'au moins {AdminUsersController.MinReasonLength} caractères est obligatoire." });

        var title = await _db.Subjects.AsNoTracking().Where(s => s.Id == id && !s.IsDeleted).Select(s => s.Title).FirstOrDefaultAsync();
        if (title == null) return NotFound(new { success = false, error = "Contenu introuvable." });

        var result = await _removal.RemoveAsync(id);
        if (result == null) return NotFound(new { success = false, error = "Contenu introuvable." });

        await this.AuditAsync(_audit, AdminAuditActions.CatalogItemDeleted, "Subject", id, title,
            after: new { result.RefundedBuyers, result.RefundedXaf, result.Failures }, reason: reason);

        return Ok(new
        {
            success = true,
            data = new { refundedBuyers = result.RefundedBuyers, refundedXaf = result.RefundedXaf, failures = result.Failures },
        });
    }

    // ── Acheteurs et accès (19/12/2026) ─────────────────────────────────────
    // Cas d'origine : un élève paie une épreuve dont le fichier avait été perdu dans le stockage ;
    // l'épreuve est remise en ligne, parfois sur une NOUVELLE fiche. L'accès suit la commande payée
    // de la fiche achetée (ContentAccessService, LibraryController) : l'acheteur ne voyait donc pas
    // la nouvelle fiche. Remettre l'accès crée pour lui une commande à 0 FCFA, « completed », sur la
    // fiche cible : la visionneuse et « Mes épreuves » la reconnaissent sans autre changement, et
    // l'achat d'origine (montant, paiement, remboursement) reste intact.

    public sealed class TransferBuyersRequest
    {
        public int TargetId { get; set; }
        public string? Reason { get; set; }
        /// <summary>Limiter à ces acheteurs (identifiants internes) ; vide = tous.</summary>
        public List<int>? UserIds { get; set; }
    }

    public sealed class GrantAccessRequest
    {
        /// <summary>Adresse e-mail, identifiant public ou numéro du compte.</summary>
        public string? User { get; set; }
        public string? Reason { get; set; }
    }

    private IQueryable<OrderItem> PaidItems(int subjectId) => _db.OrderItems.Where(oi =>
        oi.SubjectId == subjectId && oi.Order.UserId != null && PaidOrderStatus.All.Contains(oi.Order.Status.ToLower()));

    [HttpGet("{id:int}/buyers")]
    public async Task<IActionResult> Buyers(int id)
    {
        // Une fiche supprimée garde ses acheteurs : c'est justement le cas à réparer
        // (épreuve au fichier cassé, remise en ligne sous une nouvelle fiche).
        if (!await _db.Subjects.IgnoreQueryFilters().AnyAsync(s => s.Id == id))
            return NotFound(new { success = false, error = "Contenu introuvable." });
        var rows = await PaidItems(id).AsNoTracking()
            .Select(oi => new
            {
                userId = oi.Order.UserId!.Value,
                name = (oi.Order.User!.FirstName + " " + oi.Order.User.LastName).Trim(),
                email = oi.Order.User.Email,
                paidAt = oi.Order.CompletedDate ?? oi.Order.CreatedAt,
                amount = oi.PriceAtPurchase,
                orderNumber = oi.Order.OrderNumber,
                transferred = oi.Order.PaymentMethod == "access_transfer",
            })
            .OrderByDescending(r => r.paidAt)
            .ToListAsync();
        return Ok(new { success = true, data = rows });
    }

    [HttpPost("{id:int}/transfer-buyers")]
    public async Task<IActionResult> TransferBuyers(int id, [FromBody] TransferBuyersRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length < AdminUsersController.MinReasonLength)
            return BadRequest(new { success = false, code = "reason_required", error = $"Un motif d'au moins {AdminUsersController.MinReasonLength} caractères est obligatoire." });
        if (request.TargetId == id)
            return BadRequest(new { success = false, error = "Choisissez une autre fiche que celle achetée." });
        var source = await _db.Subjects.IgnoreQueryFilters().AsNoTracking().Where(s => s.Id == id).Select(s => new { s.Id, s.Title }).FirstOrDefaultAsync();
        var target = await _db.Subjects.AsNoTracking().Where(s => s.Id == request.TargetId && !s.IsDeleted)
            .Select(s => new { s.Id, s.Title, s.IsPublished }).FirstOrDefaultAsync();
        if (source == null || target == null) return NotFound(new { success = false, error = "Contenu introuvable." });

        var buyers = await PaidItems(id).Select(oi => oi.Order.UserId!.Value).Distinct().ToListAsync();
        if (request.UserIds is { Count: > 0 }) buyers = buyers.Intersect(request.UserIds).ToList();
        var already = await PaidItems(target.Id).Select(oi => oi.Order.UserId!.Value).Distinct().ToListAsync();
        var toGrant = buyers.Except(already).ToList();

        foreach (var userId in toGrant)
            await GrantAsync(userId, target.Id, target.Title, $"Accès remis depuis la fiche #{source.Id} « {source.Title} » : {request.Reason.Trim()}");

        await this.AuditAsync(_audit, AdminAuditActions.CatalogAccessGranted, "Subject", target.Id, target.Title,
            after: new { fromSubjectId = source.Id, granted = toGrant, alreadyOwned = buyers.Intersect(already).ToList() }, reason: request.Reason);

        return Ok(new
        {
            success = true,
            data = new { granted = toGrant.Count, alreadyOwned = buyers.Count - toGrant.Count, targetPublished = target.IsPublished },
        });
    }

    [HttpPost("{id:int}/grant")]
    public async Task<IActionResult> Grant(int id, [FromBody] GrantAccessRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length < AdminUsersController.MinReasonLength)
            return BadRequest(new { success = false, code = "reason_required", error = $"Un motif d'au moins {AdminUsersController.MinReasonLength} caractères est obligatoire." });
        var subject = await _db.Subjects.AsNoTracking().Where(s => s.Id == id && !s.IsDeleted)
            .Select(s => new { s.Id, s.Title }).FirstOrDefaultAsync();
        if (subject == null) return NotFound(new { success = false, error = "Contenu introuvable." });

        var raw = (request.User ?? "").Trim();
        int? userId = null;
        if (raw.Contains('@'))
        {
            var email = raw.ToLower();
            userId = await _db.Users.Where(u => u.Email.ToLower() == email && !u.IsDeleted).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        }
        else if (Guid.TryParse(raw, out var pub))
            userId = await _db.Users.Where(u => u.PublicId == pub && !u.IsDeleted).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        else if (int.TryParse(raw, out var n))
            userId = await _db.Users.Where(u => u.Id == n && !u.IsDeleted).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        if (userId is not { } uid) return NotFound(new { success = false, error = "Compte introuvable." });

        if (await PaidItems(subject.Id).AnyAsync(oi => oi.Order.UserId == uid))
            return Ok(new { success = true, data = new { granted = 0, alreadyOwned = 1 } });

        await GrantAsync(uid, subject.Id, subject.Title, $"Accès donné par l'administration : {request.Reason.Trim()}");
        await this.AuditAsync(_audit, AdminAuditActions.CatalogAccessGranted, "Subject", subject.Id, subject.Title,
            after: new { userId = uid }, reason: request.Reason);
        return Ok(new { success = true, data = new { granted = 1, alreadyOwned = 0 } });
    }

    [HttpPost("{id:int}/notify-buyers")]
    public async Task<IActionResult> NotifyBuyers(int id)
    {
        var subject = await _db.Subjects.AsNoTracking().Where(s => s.Id == id && !s.IsDeleted)
            .Select(s => new { s.Id, s.Title }).FirstOrDefaultAsync();
        if (subject == null) return NotFound(new { success = false, error = "Contenu introuvable." });
        var buyers = await PaidItems(id).Select(oi => oi.Order.UserId!.Value).Distinct().ToListAsync();
        foreach (var uid in buyers) await NotifyAvailableAsync(uid, subject.Id, subject.Title);
        return Ok(new { success = true, data = new { notified = buyers.Count } });
    }

    /// <summary>Commande à 0 FCFA, déjà réglée, portant la fiche : c'est ce que lisent l'accès et la bibliothèque.</summary>
    private async Task GrantAsync(int userId, int subjectId, string title, string notes)
    {
        var now = DateTime.UtcNow;
        var order = new Order
        {
            UserId = userId,
            OrderNumber = $"ACC-{now:yyyyMMddHHmmss}-{subjectId}-{userId}",
            TotalAmount = 0,
            Status = "completed",
            PaymentMethod = "access_transfer",
            CreatedAt = now,
            OrderDate = now,
            CompletedDate = now,
            Notes = notes.Length > 1000 ? notes[..1000] : notes,
        };
        order.Items.Add(new OrderItem { SubjectId = subjectId, PriceAtPurchase = 0, Title = title });
        _db.Orders.Add(order);
        await _db.SaveChangesAsync();
        await NotifyAvailableAsync(userId, subjectId, title);
    }

    private Task NotifyAvailableAsync(int userId, int subjectId, string title) =>
        _ntfy.PublishLocalizedAsync(_db, $"winplus-user-{userId}",
            new("Votre épreuve est disponible", "Your paper is available"),
            new($"« {title} » est de nouveau lisible. Retrouvez-la dans Mes épreuves. Merci pour votre patience.",
                $"\"{title}\" can be read again. Find it in My papers. Thank you for your patience."),
            userId: userId, type: "CatalogAccess", relatedEntityType: "Subject", relatedEntityId: subjectId);
}

