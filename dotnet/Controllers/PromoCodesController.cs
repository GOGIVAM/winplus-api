using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Backend.Services;
using Backend.Models.DTOs;
using Backend.Extensions;

namespace Backend.Controllers;

[ApiController]
[Route("api/promo-codes")]
public class PromoCodesController : ControllerBase
{
    private readonly IPromoCodeService _promoCodeService;
    private readonly ILogger<PromoCodesController> _logger;
    private readonly IAdminAuditService _audit;

    public PromoCodesController(IPromoCodeService promoCodeService, ILogger<PromoCodesController> logger, IAdminAuditService audit)
    {
        _promoCodeService = promoCodeService;
        _logger = logger;
        _audit = audit;
    }

    private static object Summary(PromoCodeDto p) => new
    {
        p.Code, p.DiscountType, p.DiscountValue, p.UsageLimit, p.ValidUntil, p.IsActive, p.AppliesTo,
        // Lot 9.7b : champs du modèle de promotion unifié (essai, durée de la remise, éligibilité).
        p.Promotion.Kind, p.Promotion.RequiresCode, p.Promotion.Audiences, p.Promotion.PlanIds, p.Promotion.BillingPeriods,
        p.Promotion.SubscriptionDuration, p.Promotion.DurationPeriods, p.Promotion.TrialDays, p.Promotion.BonusTokens, p.Promotion.Eligibility,
    };

    /// <summary>
    /// Create a new promo code (admin only)
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Backend.Extensions.AuthorizationPolicies.SubscriptionManagement)]
    public async Task<IActionResult> CreatePromoCode([FromBody] CreatePromoCodeRequest request)
    {
        try
        {
            var adminUserId = User.GetUserId();
            var promoCode = await _promoCodeService.CreatePromoCodeAsync(adminUserId, request);
            await this.AuditAsync(_audit, Backend.Models.Entities.AdminAuditActions.PromoCodeCreated, "PromoCode", promoCode.Id,
                promoCode.Code, after: Summary(promoCode));

            return CreatedAtAction(
                nameof(GetPromoCodeByCode),
                new { code = promoCode.Code },
                new
                {
                    success = true,
                    data = promoCode,
                    message = "Promo code created successfully",
                    timestamp = DateTime.UtcNow
                });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating promo code");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Validate a promo code without applying it
    /// </summary>
    [HttpPost("validate")]
    [Authorize]
    public async Task<IActionResult> ValidatePromoCode([FromBody] ValidatePromoCodeRequest request)
    {
        try
        {
            var userId = User.GetUserId();
            var result = await _promoCodeService.ValidatePromoCodeAsync(userId, request);

            return Ok(new
            {
                success = true,
                data = result,
                timestamp = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error validating promo code");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Apply a promo code to an order
    /// </summary>
    [HttpPost("apply")]
    [Authorize]
    public async Task<IActionResult> ApplyPromoCode([FromBody] dynamic request)
    {
        try
        {
            var userId = User.GetUserId();
            
            // Parse request
            string code = request.code;
            int orderId = request.orderId;

            if (string.IsNullOrEmpty(code))
                return BadRequest(new { error = "Promo code is required" });

            var result = await _promoCodeService.ApplyPromoCodeAsync(userId, orderId, code);

            if (!result)
                return BadRequest(new { error = "Failed to apply promo code" });

            return Ok(new
            {
                success = true,
                message = "Promo code applied successfully",
                timestamp = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error applying promo code");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Get all active promo codes (public)
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Backend.Extensions.AuthorizationPolicies.SubscriptionManagement)] // audit des accès du 28/11/2026 : codes réservés lisibles sans compte
    public async Task<IActionResult> GetAllPromoCodes()
    {
        try
        {
            var promoCodes = await _promoCodeService.GetAllPromoCodesAsync();

            return Ok(new
            {
                success = true,
                data = promoCodes,
                count = promoCodes.Count,
                timestamp = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting promo codes");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Get all promo codes including inactive (admin only)
    /// </summary>
    [HttpGet("admin")]
    [Authorize(Policy = Backend.Extensions.AuthorizationPolicies.SubscriptionManagement)]
    public async Task<IActionResult> GetAllPromoCodesAdmin()
    {
        try
        {
            var promoCodes = await _promoCodeService.GetAllPromoCodesAsync(includeInactive: true);

            return Ok(new
            {
                success = true,
                data = promoCodes,
                count = promoCodes.Count,
                timestamp = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting promo codes for admin");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Get promo code by code
    /// </summary>
    [HttpGet("{code}")]
    [Authorize(Policy = Backend.Extensions.AuthorizationPolicies.SubscriptionManagement)] // audit des accès du 28/11/2026 : codes réservés lisibles sans compte
    public async Task<IActionResult> GetPromoCodeByCode(string code)
    {
        try
        {
            var promoCode = await _promoCodeService.GetPromoCodeByCodeAsync(code);

            if (promoCode == null)
                return NotFound(new { error = "Promo code not found" });

            return Ok(new
            {
                success = true,
                data = promoCode,
                timestamp = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting promo code");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Deactivate a promo code (admin only)
    /// </summary>
    [HttpDelete("{id}")]
    [Authorize(Policy = Backend.Extensions.AuthorizationPolicies.SubscriptionManagement)]
    public async Task<IActionResult> DeactivatePromoCode(int id)
    {
        try
        {
            var result = await _promoCodeService.DeactivatePromoCodeAsync(id);

            if (!result)
                return NotFound(new { error = "Promo code not found" });

            // Lot 9.7a (18.7) : la route DELETE désactive (le code et son
            // historique d'usage restent) ; l'écran l'affiche « Désactiver ».
            await this.AuditAsync(_audit, Backend.Models.Entities.AdminAuditActions.PromoCodeDeactivated, "PromoCode", id,
                after: new { isActive = false });

            return Ok(new
            {
                success = true,
                message = "Code promo désactivé",
                timestamp = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deactivating promo code");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Update an existing promo code (admin only)
    /// </summary>
    [HttpPut("{id}")]
    [Authorize(Policy = Backend.Extensions.AuthorizationPolicies.SubscriptionManagement)]
    public async Task<IActionResult> UpdatePromoCode(int id, [FromBody] UpdatePromoCodeRequest request)
    {
        try
        {
            var updated = await _promoCodeService.UpdatePromoCodeAsync(id, request);
            if (updated == null)
                return NotFound(new { error = "Promo code not found" });
            await this.AuditAsync(_audit, Backend.Models.Entities.AdminAuditActions.PromoCodeUpdated, "PromoCode", id,
                updated.Code, after: Summary(updated));

            return Ok(new
            {
                success = true,
                data = updated,
                timestamp = DateTime.UtcNow
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating promo code {PromoCodeId}", id);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Toggle promo code active status (admin only)
    /// </summary>
    [HttpPatch("{id}/status")]
    [Authorize(Policy = Backend.Extensions.AuthorizationPolicies.SubscriptionManagement)]
    public async Task<IActionResult> UpdatePromoCodeStatus(int id, [FromBody] UpdatePromoCodeStatusRequest request)
    {
        try
        {
            bool result;
            if (request.IsActive)
                result = await _promoCodeService.ActivatePromoCodeAsync(id);
            else
                result = await _promoCodeService.DeactivatePromoCodeAsync(id);

            if (!result)
                return NotFound(new { error = "Promo code not found" });

            await this.AuditAsync(_audit, request.IsActive
                    ? Backend.Models.Entities.AdminAuditActions.PromoCodeUpdated
                    : Backend.Models.Entities.AdminAuditActions.PromoCodeDeactivated,
                "PromoCode", id, after: new { isActive = request.IsActive });

            return Ok(new
            {
                success = true,
                message = request.IsActive ? "Promo code activated successfully" : "Promo code deactivated successfully",
                timestamp = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating promo code status");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }
}

public record UpdatePromoCodeStatusRequest(bool IsActive);
