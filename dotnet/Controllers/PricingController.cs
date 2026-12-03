using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services.Entitlements;

namespace Backend.Controllers;

/// <summary>
/// Tarification publique (lot 9.7b). Tout est servi depuis la grille versionnée
/// (PlanVersions, PlanPrices, PlanEntitlements) : prix TTC par période et
/// uniquement les droits réellement appliqués par le serveur. Les anciens
/// endpoints fondés sur les colonnes historiques de PricingPlans (prix unique,
/// fonctionnalités en texte libre, /compare, /plans/{id}) et sur l'entité
/// Promotion (supprimée) ont été retirés.
/// </summary>
[ApiController]
[Route("api/pricing")]
[Produces("application/json")]
public class PricingController : ControllerBase
{
    private readonly PlanCatalogService _plans;

    public PricingController(PlanCatalogService plans) => _plans = plans;

    private static string? AudienceOf(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "students" or "student" or "eleve" => PlanAudiences.Student,
        "parents" or "parent" => PlanAudiences.Parent,
        "teachers" or "teacher" or "professeur" => PlanAudiences.Teacher,
        _ => "invalid",
    };

    /// <summary>
    /// GET /api/pricing/catalog?audience=student : plans en vente par public,
    /// version publiée, prix TTC par période, multiplicateur WinAI et droits.
    /// Sans public : les trois publics.
    /// </summary>
    [HttpGet("catalog")]
    [OutputCache(PolicyName = CachePolicies.LecturePublique)]
    public async Task<IActionResult> GetCatalog([FromQuery] string? audience = null)
    {
        var a = AudienceOf(audience);
        if (a == "invalid") return BadRequest(new { error = "Public invalide (student, parent ou teacher)." });
        var audiences = a == null ? PlanAudiences.All : new[] { a };
        var result = new Dictionary<string, object>();
        foreach (var x in audiences)
            result[x] = await _plans.PublicCardsAsync(x, HttpContext.RequestAborted);
        return Ok(new { data = result, periods = BillingPeriods.All });
    }

    /// <summary>
    /// GET /api/pricing/licenses : grille publique des licences d'établissement
    /// (lot 9.7b étape 4, décision 18.21), prix TTC par élève et par an.
    /// </summary>
    [HttpGet("licenses")]
    [OutputCache(PolicyName = CachePolicies.LecturePublique)]
    public IActionResult GetLicenseGrid()
    {
        // 03/12/2026 : prix, minimum et essai réglables par l'admin (réglages « license.* »).
        var p = LicensePricing.From(HttpContext?.RequestServices);
        return Ok(new
    {
        minSeats = LicensePolicy.MinStudentSeatsFor(Backend.Utils.InstitutionModes.Ecole, p),
        studentsPerTeacherSeat = LicensePolicy.StudentsPerTeacherSeat,
        minTeacherSeats = LicensePolicy.MinTeacherSeats,
        tiers = new[]
        {
            new { tier = LicenseTiers.School, label = "École", fromSeats = LicensePolicy.MinStudentSeatsFor(Backend.Utils.InstitutionModes.Ecole, p), toSeats = (int?)199, yearlyPerSeatTtc = LicensePolicy.YearlyPricePerSeat(20, p) },
            new { tier = LicenseTiers.Establishment, label = "Établissement", fromSeats = 200, toSeats = (int?)999, yearlyPerSeatTtc = LicensePolicy.YearlyPricePerSeat(200, p) },
            new { tier = LicenseTiers.Network, label = "Réseau", fromSeats = 1000, toSeats = (int?)null, yearlyPerSeatTtc = LicensePolicy.YearlyPricePerSeat(1000, p) },
        },
        studentRights = new[] { "Catalogue complet en lecture", "Plan d'étude et session guidée", "Exam Coach", "Bonus d'usage WinAI ajouté au plan de l'élève" },
        teacherRights = new[] { "Outils du plan Pro (10 classes de 100 élèves)", "Génération de quiz et correction assistée", "Part de 75 % sur le tutorat si son plan est inférieur" },
        institutionRights = new[] { "Tableau de bord, élèves à risque, plan d'action et prévisions WinAI", "Rapports dans l'application et export CSV" },
        trialDays = LicensePolicy.DefaultTrialDays,
        trialSeats = LicensePolicy.TrialSeatsFor(Backend.Utils.InstitutionModes.Ecole, p),
        // 03/12/2026 : minimum, essai et prix selon le mode (école ; prépa et groupe de tutorat moins chers).
        byMode = Backend.Utils.InstitutionModes.All.Select(m => new
        {
            mode = m,
            minSeats = LicensePolicy.MinStudentSeatsFor(m, p),
            trialSeats = LicensePolicy.TrialSeatsFor(m, p),
            pricePercent = LicensePolicy.ModePricePercent(m, p),
            yearlyPerSeatTtc = new[] { LicensePolicy.YearlyPricePerSeat(20, m, p), LicensePolicy.YearlyPricePerSeat(200, m, p), LicensePolicy.YearlyPricePerSeat(1000, m, p) },
        }),
    });
    }

    /// <summary>
    /// GET /api/pricing/plans?audience=student (ou category=students, forme
    /// historique) : liste plate des cartes d'un public.
    /// </summary>
    [HttpGet("plans")]
    [OutputCache(PolicyName = CachePolicies.LecturePublique)]
    public async Task<IActionResult> GetPlans([FromQuery] string? audience = null, [FromQuery] string? category = null)
    {
        var a = AudienceOf(audience ?? category);
        if (a == "invalid") return BadRequest(new { error = "Public invalide (student, parent ou teacher)." });
        var list = new List<PlanCardDto>();
        foreach (var x in a == null ? PlanAudiences.All : new[] { a })
            list.AddRange(await _plans.PublicCardsAsync(x, HttpContext.RequestAborted));
        return Ok(new { data = list, success = true });
    }
}
