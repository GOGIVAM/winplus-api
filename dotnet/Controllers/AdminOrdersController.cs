using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;

using Backend.Utils;

namespace Backend.Controllers;

/// <summary>
/// Écran « Commandes » (lot 9.7a, suivi 18.1) : vraies commandes, paginées et
/// filtrées en base, avec leur détail. L'écran lisait jusqu'ici au plus 50
/// PAIEMENTS (GET /admin/payments), affichait un mode de paiement écrit en
/// dur et un bouton « Voir » sans effet.
///
///   GET /api/admin/orders?q=&amp;status=&amp;page=&amp;pageSize=   (≤ 100)
///   GET /api/admin/orders/{id}                         détail : lignes, paiements, remboursement
/// </summary>
[ApiController]
[Route("api/admin/orders")]
[Authorize(Policy = "AdminOnly")]
[Produces("application/json")]
public class AdminOrdersController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public AdminOrdersController(ApplicationDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.Orders.AsNoTracking().Where(o => !o.IsDeleted);
        if (!string.IsNullOrWhiteSpace(status) && status != "all")
        {
            var s = status.Trim().ToLower();
            query = s == "completed"
                ? query.Where(o => o.Status.ToLower() == "completed" || o.Status.ToLower() == "paid")
                : query.Where(o => o.Status.ToLower() == s);
        }
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLower();
            query = query.Where(o => o.OrderNumber.ToLower().Contains(term)
                || (o.User != null && (o.User.Email.ToLower().Contains(term)
                    || (o.User.FirstName + " " + o.User.LastName).ToLower().Contains(term)))
                || (o.GuestEmail != null && o.GuestEmail.ToLower().Contains(term)));
        }

        var total = await query.CountAsync();
        var totalAmount = await query.Where(o => o.Status.ToLower() == "completed" || o.Status.ToLower() == "paid")
            .SumAsync(o => (decimal?)o.TotalAmount) ?? 0m;
        var items = await query.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new
            {
                id = o.Id,
                publicId = o.PublicId,
                orderNumber = o.OrderNumber,
                status = o.Status.ToLower(),
                totalAmount = o.TotalAmount,
                discountAmount = o.DiscountAmount,
                paymentMethod = o.PaymentMethod,
                @operator = o.Payments.OrderByDescending(p => p.CreatedAt).Select(p => p.Operator).FirstOrDefault(),
                itemsCount = o.Items.Count,
                createdAt = o.CreatedAt,
                completedAt = o.CompletedDate,
                customerName = o.User != null ? (o.User.FirstName + " " + o.User.LastName).Trim() : o.GuestName,
                customerEmail = o.User != null ? o.User.Email : o.GuestEmail,
                userId = o.UserId,
            })
            .ToListAsync();

        return Ok(new { success = true, data = new { items, total, page, pageSize, totalPaidAmount = totalAmount } });
    }

    [HttpGet("{id:entityref}")]
    public async Task<IActionResult> Detail([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Orders.ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var order = await _db.Orders.AsNoTracking()
            .Where(o => o.Id == id)
            .Select(o => new
            {
                id = o.Id,
                publicId = o.PublicId,
                orderNumber = o.OrderNumber,
                status = o.Status.ToLower(),
                totalAmount = o.TotalAmount,
                discountAmount = o.DiscountAmount,
                promoCode = o.PromoCode,
                referralCode = o.ReferralCode,
                paymentMethod = o.PaymentMethod,
                notes = o.Notes,
                createdAt = o.CreatedAt,
                completedAt = o.CompletedDate,
                updatedAt = o.UpdatedAt,
                customer = o.User == null
                    ? new { id = (int?)null, name = o.GuestName, email = o.GuestEmail, role = (string?)null }
                    : new { id = (int?)o.User.Id, name = (o.User.FirstName + " " + o.User.LastName).Trim(), email = o.User.Email, role = (string?)o.User.Role },
                items = o.Items.Select(i => new
                {
                    id = i.Id,
                    subjectId = i.CourseId == null ? (int?)i.SubjectId : null,
                    courseId = i.CourseId,
                    title = i.Course != null ? i.Course.Title : i.Subject != null ? i.Subject.Title : null,
                    kind = i.CourseId != null ? "formation" : "contenu",
                    price = i.PriceAtPurchase,
                }).ToList(),
                payments = o.Payments.OrderByDescending(p => p.CreatedAt).Select(p => new
                {
                    id = p.Id,
                    amount = p.Amount,
                    currency = p.Currency,
                    status = p.Status,
                    method = p.PaymentMethod,
                    @operator = p.Operator,
                    reference = p.TransactionId ?? p.NotchpayReference,
                    fee = p.FeeAmount,
                    createdAt = p.CreatedAt,
                    completedAt = p.CompletedAt,
                    error = p.ErrorMessage,
                }).ToList(),
            })
            .FirstOrDefaultAsync();
        if (order == null) return NotFound(new { success = false, error = "Commande introuvable." });

        // Une épreuve achetée puis supprimée (fichier cassé, remise en ligne sous une nouvelle fiche)
        // disparaît du filtre global : sans ceci, l'article s'affichait « — » et l'admin ne
        // retrouvait ni son nom ni son numéro de fiche pour remettre l'accès à l'acheteur.
        var subjectIds = order.items.Where(i => i.subjectId != null).Select(i => i.subjectId!.Value).Distinct().ToList();
        var subjects = await _db.Subjects.IgnoreQueryFilters().AsNoTracking()
            .Where(s => subjectIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Title, s.IsDeleted, s.IsPublished })
            .ToDictionaryAsync(s => s.Id);
        var items = order.items.Select(i =>
        {
            var s = i.subjectId is { } sid && subjects.TryGetValue(sid, out var found) ? found : null;
            return new
            {
                i.id, i.subjectId, i.courseId, i.kind, i.price,
                title = i.title ?? s?.Title,
                subjectDeleted = s?.IsDeleted ?? false,
                subjectPublished = s?.IsPublished ?? false,
            };
        }).ToList();

        var refund = await _db.CatalogRefundDecisions.AsNoTracking().FirstOrDefaultAsync(d => d.OrderId == id);
        return Ok(new
        {
            success = true,
            data = new
            {
                order = new
                {
                    order.id, order.publicId, order.orderNumber, order.status, order.totalAmount, order.discountAmount,
                    order.promoCode, order.referralCode, order.paymentMethod, order.notes, order.createdAt,
                    order.completedAt, order.updatedAt, order.customer, items, order.payments,
                },
                refund = refund == null ? null : new { refund.RefundXaf, refund.FeeXaf, refund.BalancePartXaf, refund.PaymentKind, refund.DecidedAt },
            },
        });
    }
}
