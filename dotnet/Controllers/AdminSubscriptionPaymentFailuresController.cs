using Backend.Utils;
using Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers;

/// <summary>
/// Paiements d'abonnement échoués ou expirés, pour que l'administrateur
/// recontacte les personnes qui ont essayé de souscrire sans y parvenir.
/// Chaque nouvel échec crée aussi une notification administrateur (type
/// « SubscriptionPaymentFailed », voir <see cref="SubscriptionPaymentFailureAlerts"/>) ;
/// cette liste couvre en plus les échecs enregistrés avant ces alertes.
///
/// GET /api/admin/subscription-payment-failures?days=90
/// GET /api/admin/subscription-payment-failures/{paymentId}
/// </summary>
[ApiController]
[Route("api/admin/subscription-payment-failures")]
[Authorize(Policy = "AdminOnly")]
public class AdminSubscriptionPaymentFailuresController : ControllerBase
{
    private readonly ISubscriptionPaymentFailureAlerts _failures;

    public AdminSubscriptionPaymentFailuresController(ISubscriptionPaymentFailureAlerts failures)
    {
        _failures = failures;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int days = 90, [FromQuery] int limit = 200)
    {
        days = Math.Clamp(days, 1, 730);
        limit = Math.Clamp(limit, 1, 500);
        var data = await _failures.ListAsync(DateTime.UtcNow.AddDays(-days), limit);
        return Ok(new { success = true, data, total = data.Count });
    }

    [HttpGet("{paymentId:entityref}")]
    public async Task<IActionResult> Get([FromRoute(Name = "paymentId")] string paymentIdRef)
    {
        if (await HttpContext.ResolveRefAsync(paymentIdRef, db => db.Payments) is not { } paymentId) return NotFound();
        var failure = await _failures.GetAsync(paymentId);
        return failure == null ? NotFound() : Ok(new { success = true, data = failure });
    }
}
