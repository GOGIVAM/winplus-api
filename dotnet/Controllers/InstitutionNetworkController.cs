using Backend.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services;

namespace Backend.Controllers;

public record InstitutionLinkRequest(int? InstitutionId, int? TeacherId);
public record AssignStudentRequest(int TeacherId, int StudentId);
public record RequestStudentAccessRequest(int StudentId, int InstitutionId);

/// <summary>
/// Fusion Réseau/Mode Tuteur (design confirmé avec le produit) :
///   1. Affiliation prof/tuteur ↔ institution, bidirectionnelle, révocable des
///      deux côtés  même mécanique que TeacherStudentLinksController.
///   2. Une fois affilié, le prof voit (lecture seule) les élèves de
///      l'institution (InstitutionStudents), sans pouvoir les contacter.
///   3. Passage visible → en contact par l'une des 3 portes :
///      a) l'institution assigne directement (AssignStudent)
///      b) le prof demande l'accès (RequestStudentAccess), validée par une
///         hiérarchie à deux étapes sur TeacherStudentAccessRequests : d'abord
///         un filtre administratif par l'institution (Stage="institution"),
///         puis le consentement de l'élève OU d'un parent lié (Stage="consent",
///         premier qui répond, refus définitif et non contournable par
///         l'institution)  voir TeacherStudentAccessRequest.cs pour le détail
///      c) l'élève écrit en premier (déjà couvert par la messagerie existante,
///         rien à faire ici)
/// </summary>
[ApiController]
[Route("api/institution-network")]
[Authorize]
public class InstitutionNetworkController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<InstitutionNetworkController> _logger;
    private readonly INtfyService _ntfy;
    private readonly ITutorVerificationService _tutorVerification;

    public InstitutionNetworkController(ApplicationDbContext db, ILogger<InstitutionNetworkController> logger, INtfyService ntfy,
        ITutorVerificationService tutorVerification)
    {
        _db = db;
        _logger = logger;
        _ntfy = ntfy;
        _tutorVerification = tutorVerification;
    }

    /// <summary>
    /// Établissement géré par l'appelant : seulement pour le compte de l'établissement (rôle institution).
    /// Audit des accès du 30/11 : élèves et professeurs portent aussi un InstitutionId ; un élève validait ou
    /// rejetait les demandes d'accès réservées à l'établissement, et pouvait retirer le rattachement d'un
    /// professeur (accepter, refuser, révoquer une affiliation).
    /// </summary>
    private async Task<int?> MyInstitutionIdAsync(int userId) =>
        await _db.Users.Where(u => u.Id == userId && u.Role == "institution").Select(u => u.InstitutionId).FirstOrDefaultAsync();

    // ───────────────────────── Recherche ─────────────────────────

    /// <summary>
    /// Institutions disponibles pour affiliation. Sans texte de recherche,
    /// renvoie la liste (l'utilisateur doit pouvoir parcourir les institutions
    /// disponibles pour envoyer une demande, pas seulement taper un nom exact
    /// qu'il ne connaît pas encore).
    /// </summary>
    [HttpGet("search-institutions")]
    public async Task<IActionResult> SearchInstitutions([FromQuery] string? q)
    {
        // 03/12/2026 : un établissement créé par inscription autonome n'apparaît qu'après vérification par l'équipe.
        var query = _db.Institutions.AsNoTracking().Where(i => !i.IsDeleted && i.IsActive && i.VerifiedAt != null);

        if (!string.IsNullOrWhiteSpace(q))
        {
            var lq = q.ToLower();
            query = query.Where(i => i.Name.ToLower().Contains(lq));
        }

        var results = await query
            .OrderBy(i => i.Name)
            .Select(i => new { i.Id, i.PublicId, i.Name, i.City, i.Country, i.Type })
            .Take(30)
            .ToListAsync();

        return Ok(results);
    }

    /// <summary>Une institution cherche un prof à inviter.</summary>
    [HttpGet("search-teachers")]
    public async Task<IActionResult> SearchTeachers([FromQuery] string q)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length < 2)
            return BadRequest(new { error = "Requête trop courte" });

        var lq = q.ToLower();
        var results = await _db.Users.AsNoTracking()
            .Where(u => !u.IsDeleted && u.Role == "teacher" &&
                        (u.Email.ToLower().Contains(lq) || (u.FirstName + " " + u.LastName).ToLower().Contains(lq)))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email, u.AvatarUrl })
            .Take(10)
            .ToListAsync();

        return Ok(results);
    }

    // ───────────────────────── Affiliation ─────────────────────────

    /// <summary>Envoie une demande d'affiliation, dans un sens ou l'autre.</summary>
    [HttpPost("affiliation/request")]
    public async Task<IActionResult> RequestAffiliation([FromBody] InstitutionLinkRequest req)
    {
        var me = User.GetUserId();
        var myRole = User.GetUserRole();

        int institutionId, teacherId;
        if (myRole == "teacher")
        {
            if (req.InstitutionId == null) return BadRequest(new { error = "InstitutionId requis." });
            institutionId = req.InstitutionId.Value;
            teacherId = me;
        }
        else if (myRole == "institution")
        {
            if (req.TeacherId == null) return BadRequest(new { error = "TeacherId requis." });
            var myInstitutionId = await MyInstitutionIdAsync(me);
            if (myInstitutionId == null) return BadRequest(new { error = "Compte institution non rattaché à un établissement." });
            institutionId = myInstitutionId.Value;
            teacherId = req.TeacherId.Value;
        }
        else
        {
            return Forbid();
        }

        var target = await _db.Users.FindAsync(teacherId);
        if (target == null || target.Role != "teacher")
            return NotFound(new { error = "Professeur introuvable." });
        var institution = await _db.Institutions.FindAsync(institutionId);
        if (institution == null || institution.IsDeleted)
            return NotFound(new { error = "Institution introuvable." });

        var existing = await _db.InstitutionTeacherLinks
            .FirstOrDefaultAsync(l => l.InstitutionId == institutionId && l.TeacherId == teacherId);

        if (existing != null)
        {
            if (existing.Status == "accepted") return Conflict(new { error = "Affiliation déjà active." });
            if (existing.Status == "pending") return Conflict(new { error = "Demande déjà envoyée." });
            existing.Status = "pending";
            existing.InitiatedBy = me;
            existing.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            _db.InstitutionTeacherLinks.Add(new InstitutionTeacherLink
            {
                InstitutionId = institutionId,
                TeacherId = teacherId,
                Status = "pending",
                InitiatedBy = me,
            });
        }

        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    /// <summary>Demandes d'affiliation en attente, reçues par moi.</summary>
    [HttpGet("affiliation/pending")]
    public async Task<IActionResult> GetPendingAffiliations()
    {
        var me = User.GetUserId();
        var myRole = User.GetUserRole();

        IQueryable<InstitutionTeacherLink> query = _db.InstitutionTeacherLinks
            .AsNoTracking()
            .Where(l => l.Status == "pending" && l.InitiatedBy != me);

        if (myRole == "teacher")
            query = query.Where(l => l.TeacherId == me);
        else if (myRole == "institution")
        {
            var myInstitutionId = await MyInstitutionIdAsync(me);
            query = query.Where(l => l.InstitutionId == myInstitutionId);
        }
        else return Forbid();

        var pending = await query
            .Include(l => l.Institution)
            .Include(l => l.Teacher)
            .Select(l => new
            {
                l.Id,
                l.Status,
                l.CreatedAt,
                Institution = l.Institution == null ? null : new { l.Institution.Id, l.Institution.Name, l.Institution.City },
                Teacher = l.Teacher == null ? null : new { l.Teacher.Id, l.Teacher.FirstName, l.Teacher.LastName, l.Teacher.AvatarUrl },
            })
            .ToListAsync();

        return Ok(pending);
    }

    /// <summary>Accepte une demande d'affiliation.</summary>
    [HttpPut("affiliation/{id:entityref}/accept")]
    public async Task<IActionResult> AcceptAffiliation([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.InstitutionTeacherLinks) is not { } id) return NotFound();
        var me = User.GetUserId();
        var link = await _db.InstitutionTeacherLinks.FindAsync(id);
        if (link == null) return NotFound();
        if (link.InitiatedBy == me) return BadRequest(new { error = "Vous ne pouvez pas accepter votre propre demande." });
        if (!await CanActOnAffiliationAsync(link, me)) return Forbid();

        link.Status = "accepted";
        link.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        // Lot 9.7b (étude 2.3) : siège enseignant attribué à l'affiliation acceptée, s'il en reste.
        await Backend.Services.Entitlements.InstitutionLicenseService.For(_db, HttpContext?.RequestServices)
            .TryAutoAssignAsync(link.InstitutionId, SeatKinds.Teacher, link.TeacherId);
        return Ok(new { success = true });
    }

    /// <summary>Rejette une demande d'affiliation.</summary>
    [HttpPut("affiliation/{id:entityref}/reject")]
    public async Task<IActionResult> RejectAffiliation([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.InstitutionTeacherLinks) is not { } id) return NotFound();
        var me = User.GetUserId();
        var link = await _db.InstitutionTeacherLinks.FindAsync(id);
        if (link == null) return NotFound();
        if (!await CanActOnAffiliationAsync(link, me)) return Forbid();

        var wasAccepted = link.Status == "accepted";
        link.Status = "rejected";
        link.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        // Lot 5 (étape 17) : un rattachement accepté puis refusé libère aussi le siège enseignant.
        if (wasAccepted)
            await Backend.Services.Entitlements.InstitutionLicenseService.For(_db, HttpContext?.RequestServices)
                .ReleaseUserSeatsAsync(link.InstitutionId, SeatKinds.Teacher, link.TeacherId);
        // Lot 9.5 (17.11) : un rattachement accepté puis refusé fait tomber la caution de l'institution.
        if (wasAccepted)
            await _tutorVerification.OnAffiliationEndedAsync(link.InstitutionId, link.TeacherId, me, User.GetUserRole() == "teacher" ? "tutor" : "institution");
        return Ok(new { success = true });
    }

    /// <summary>Affiliations actives (prof : ses institutions ; institution : ses profs).</summary>
    [HttpGet("affiliation/mine")]
    public async Task<IActionResult> GetMyAffiliations()
    {
        var me = User.GetUserId();
        var myRole = User.GetUserRole();

        if (myRole == "teacher")
        {
            var links = await _db.InstitutionTeacherLinks.AsNoTracking()
                .Where(l => l.TeacherId == me && l.Status == "accepted")
                .Include(l => l.Institution)
                .Select(l => new { l.Id, l.PublicId, l.CreatedAt, Institution = new { l.Institution!.Id, l.Institution.PublicId, l.Institution.Name, l.Institution.City, l.Institution.Type } })
                .ToListAsync();
            return Ok(links);
        }
        if (myRole == "institution")
        {
            var myInstitutionId = await MyInstitutionIdAsync(me);
            var links = await _db.InstitutionTeacherLinks.AsNoTracking()
                .Where(l => l.InstitutionId == myInstitutionId && l.Status == "accepted")
                .Include(l => l.Teacher)
                .Select(l => new { l.Id, l.PublicId, l.CreatedAt, Teacher = new { l.Teacher!.Id, l.Teacher.FirstName, l.Teacher.LastName, l.Teacher.AvatarUrl } })
                .ToListAsync();
            return Ok(links);
        }
        return Forbid();
    }

    /// <summary>Révoque une affiliation  l'institution ou le prof peut le faire.</summary>
    [HttpDelete("affiliation/{id:entityref}")]
    public async Task<IActionResult> RevokeAffiliation([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.InstitutionTeacherLinks) is not { } id) return NotFound();
        var me = User.GetUserId();
        var link = await _db.InstitutionTeacherLinks.FindAsync(id);
        if (link == null) return NotFound();
        if (!await CanActOnAffiliationAsync(link, me)) return Forbid();

        _db.InstitutionTeacherLinks.Remove(link);
        await _db.SaveChangesAsync();
        // Lot 5 (étape 17) : le siège enseignant de la licence revient à l'établissement (il restait occupé).
        await Backend.Services.Entitlements.InstitutionLicenseService.For(_db, HttpContext?.RequestServices)
            .ReleaseUserSeatsAsync(link.InstitutionId, SeatKinds.Teacher, link.TeacherId);
        // Lot 9.5 (17.11) : la révocation du rattachement retire immédiatement
        // la vérification obtenue par la caution de cette institution (pas les autres voies).
        await _tutorVerification.OnAffiliationEndedAsync(link.InstitutionId, link.TeacherId, me, User.GetUserRole() == "teacher" ? "tutor" : "institution");
        return Ok(new { success = true });
    }

    private async Task<bool> CanActOnAffiliationAsync(InstitutionTeacherLink link, int userId)
    {
        if (link.TeacherId == userId) return true;
        var myInstitutionId = await MyInstitutionIdAsync(userId);
        return myInstitutionId == link.InstitutionId;
    }

    // ───────────────────── Visibilité (lecture seule) ─────────────────────

    /// <summary>
    /// Élèves des institutions où le prof est affilié  lecture seule, pas de
    /// contact tant qu'aucune des 3 portes n'a été franchie (voir en-tête).
    /// </summary>
    [HttpGet("visible-students")]
    public async Task<IActionResult> GetVisibleStudents()
    {
        var me = User.GetUserId();

        var institutionIds = await _db.InstitutionTeacherLinks.AsNoTracking()
            .Where(l => l.TeacherId == me && l.Status == "accepted")
            .Select(l => l.InstitutionId)
            .ToListAsync();

        if (institutionIds.Count == 0) return Ok(Array.Empty<object>());

        var alreadyLinkedIds = await _db.TeacherStudentLinks.AsNoTracking()
            .Where(l => l.TeacherId == me && l.Status == "accepted")
            .Select(l => l.StudentId)
            .ToListAsync();

        var pendingRequestStudentIds = await _db.TeacherStudentAccessRequests.AsNoTracking()
            .Where(r => r.TeacherId == me && r.Status == "pending")
            .Select(r => r.StudentId)
            .ToListAsync();

        var students = await _db.InstitutionStudents.AsNoTracking()
            .Where(s => institutionIds.Contains(s.InstitutionId) && s.Student != null && !s.Student.IsDeleted
                && s.IsActive && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted) // audit des accès du 28/11/2026
            .Select(s => new
            {
                s.StudentId,
                s.InstitutionId,
                InstitutionName = s.Institution!.Name,
                FirstName = s.Student!.FirstName,
                LastName = s.Student.LastName,
                AvatarUrl = s.Student.AvatarUrl,
                Level = s.Level ?? s.Student.Level,
                GroupName = s.GroupName,
            })
            .ToListAsync();

        var result = students.Select(s => new
        {
            s.StudentId,
            s.InstitutionId,
            s.InstitutionName,
            s.FirstName,
            s.LastName,
            s.AvatarUrl,
            s.Level,
            s.GroupName,
            hasContact = alreadyLinkedIds.Contains(s.StudentId),
            requestPending = pendingRequestStudentIds.Contains(s.StudentId),
        });

        return Ok(result);
    }

    // ───────────────────── Portes vers le contact ─────────────────────

    /// <summary>Porte 1  l'institution assigne directement un élève à un prof affilié.</summary>
    [HttpPost("assign-student")]
    public async Task<IActionResult> AssignStudent([FromBody] AssignStudentRequest req)
    {
        var me = User.GetUserId();
        var myRole = User.GetUserRole();
        if (myRole != "institution") return Forbid();

        var myInstitutionId = await MyInstitutionIdAsync(me);
        if (myInstitutionId == null) return BadRequest(new { error = "Compte institution non rattaché." });

        var affiliated = await _db.InstitutionTeacherLinks.AnyAsync(l =>
            l.InstitutionId == myInstitutionId && l.TeacherId == req.TeacherId && l.Status == "accepted");
        if (!affiliated) return BadRequest(new { error = "Ce professeur n'est pas affilié à votre établissement." });

        // Audit des accès du 28/11/2026 : un élève simplement importé (en
        // attente, voire ayant refusé) suffisait, et un lien refusé par
        // l'élève était repassé à « accepté ».
        var studentBelongs = await _db.InstitutionStudents.AnyAsync(s =>
            s.InstitutionId == myInstitutionId && s.StudentId == req.StudentId
            && s.IsActive && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted);
        if (!studentBelongs) return BadRequest(new { error = "Cet élève n'a pas confirmé son rattachement à votre établissement." });

        var existing = await _db.TeacherStudentLinks.FirstOrDefaultAsync(l =>
            l.TeacherId == req.TeacherId && l.StudentId == req.StudentId);

        if (existing != null && existing.Status == "rejected")
            return BadRequest(new { error = "Cet élève a refusé ce professeur : le lien ne peut pas être imposé." });

        if (existing != null)
        {
            existing.Status = "accepted";
            existing.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            _db.TeacherStudentLinks.Add(new TeacherStudentLink
            {
                TeacherId = req.TeacherId,
                StudentId = req.StudentId,
                Status = "accepted",
                InitiatedBy = me,
            });
        }

        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    /// <summary>Porte 2  le prof demande l'accès à un élève visible.</summary>
    [HttpPost("access-requests")]
    public async Task<IActionResult> RequestStudentAccess([FromBody] RequestStudentAccessRequest req)
    {
        var me = User.GetUserId();
        var myRole = User.GetUserRole();
        if (myRole != "teacher") return Forbid();

        var affiliated = await _db.InstitutionTeacherLinks.AnyAsync(l =>
            l.TeacherId == me && l.InstitutionId == req.InstitutionId && l.Status == "accepted");
        if (!affiliated) return BadRequest(new { error = "Vous n'êtes pas affilié à cette institution." });

        // Audit des accès (03/12/2026) : aligné sur le contrôle de mise en relation (l.383-385),
        // un élève seulement importé (en attente ou ayant refusé) ne compte pas comme rattaché.
        var studentBelongs = await _db.InstitutionStudents.AnyAsync(s =>
            s.InstitutionId == req.InstitutionId && s.StudentId == req.StudentId
            && s.IsActive && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted);
        if (!studentBelongs) return BadRequest(new { error = "Cet élève n'appartient pas à cette institution." });

        var alreadyLinked = await _db.TeacherStudentLinks.AnyAsync(l =>
            l.TeacherId == me && l.StudentId == req.StudentId && l.Status == "accepted");
        if (alreadyLinked) return Conflict(new { error = "Déjà en contact avec cet élève." });

        var existing = await _db.TeacherStudentAccessRequests.FirstOrDefaultAsync(r =>
            r.TeacherId == me && r.StudentId == req.StudentId && r.Status == "pending");
        if (existing != null) return Conflict(new { error = "Demande déjà envoyée." });

        _db.TeacherStudentAccessRequests.Add(new TeacherStudentAccessRequest
        {
            TeacherId = me,
            StudentId = req.StudentId,
            InstitutionId = req.InstitutionId,
        });
        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    /// <summary>
    /// Demandes d'accès en attente que JE peux traiter  selon la hiérarchie à
    /// deux étapes : l'institution ne voit que les demandes encore à l'étape
    /// "institution" (filtre administratif) ; l'élève et ses parents liés ne
    /// voient que celles déjà passées à l'étape "consent"  jamais avant, pour
    /// ne pas les notifier d'une demande qui pourrait être rejetée sans eux.
    /// </summary>
    [HttpGet("access-requests/pending")]
    public async Task<IActionResult> GetPendingAccessRequests()
    {
        var me = User.GetUserId();
        var myRole = User.GetUserRole();

        IQueryable<TeacherStudentAccessRequest> query = _db.TeacherStudentAccessRequests.AsNoTracking()
            .Where(r => r.Status == "pending");

        if (myRole == "student")
        {
            query = query.Where(r => r.StudentId == me && r.Stage == "consent");
        }
        else if (myRole == "institution")
        {
            var myInstitutionId = await MyInstitutionIdAsync(me);
            query = query.Where(r => r.InstitutionId == myInstitutionId && r.Stage == "institution");
        }
        else if (myRole == "parent")
        {
            var myChildrenIds = await _db.ParentStudentLinks.AsNoTracking()
                .Where(l => l.ParentId == me && l.Status == "accepted")
                .Select(l => l.StudentId)
                .ToListAsync();
            query = query.Where(r => myChildrenIds.Contains(r.StudentId) && r.Stage == "consent");
        }
        else
        {
            return Ok(Array.Empty<object>());
        }

        var pending = await query
            .Include(r => r.Teacher)
            .Include(r => r.Student)
            .Include(r => r.Institution)
            .Select(r => new
            {
                r.Id,
                r.CreatedAt,
                r.Stage,
                Teacher = new { r.Teacher!.Id, r.Teacher.FirstName, r.Teacher.LastName, r.Teacher.AvatarUrl },
                Student = new { r.Student!.Id, r.Student.FirstName, r.Student.LastName },
                Institution = new { r.Institution!.Id, r.Institution.Name },
            })
            .ToListAsync();

        return Ok(pending);
    }

    /// <summary>
    /// Approuve une demande d'accès. Étape "institution" : fait passer la
    /// demande à l'étape "consent" (pas encore une acceptation finale) et
    /// notifie l'élève + ses parents liés. Étape "consent" : acceptation
    /// finale, crée le lien prof-élève et notifie toutes les parties.
    /// </summary>
    [HttpPut("access-requests/{id:entityref}/accept")]
    public async Task<IActionResult> AcceptAccessRequest([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherStudentAccessRequests) is not { } id) return NotFound();
        var me = User.GetUserId();
        var request = await _db.TeacherStudentAccessRequests
            .Include(r => r.Teacher).Include(r => r.Student).Include(r => r.Institution)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (request == null) return NotFound();
        if (request.Status != "pending") return Conflict(new { error = "Cette demande a déjà été traitée." });

        if (request.Stage == "institution")
        {
            var myInstitutionId = await MyInstitutionIdAsync(me);
            if (myInstitutionId == null || myInstitutionId != request.InstitutionId) return Forbid();

            // Transition atomique : si deux membres de l'institution valident au
            // même instant, un seul UPDATE conditionné sur (Status=pending ET
            // Stage=institution) peut réussir  la lecture Status/Stage faite plus
            // haut ne suffirait pas seule à empêcher un double traitement.
            var claimed = await _db.TeacherStudentAccessRequests
                .Where(r => r.Id == id && r.Status == "pending" && r.Stage == "institution")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.InstitutionApprovedBy, me)
                    .SetProperty(r => r.InstitutionRespondedAt, DateTime.UtcNow)
                    .SetProperty(r => r.Stage, "consent"));
            if (claimed == 0) return Conflict(new { error = "Cette demande a déjà été traitée." });

            // Status reste "pending" : le filtre administratif est passé, mais
            // rien n'est encore acquis  seuls l'élève ou un parent lié
            // peuvent maintenant donner le consentement final.
            await NotifyConsentStageStartedAsync(request);
            await _db.SaveChangesAsync();
        }
        else // Stage == "consent"
        {
            if (!await CanGiveConsentAsync(request, me)) return Forbid();

            // Même garde atomique : élève et parent(s) liés sont tous deux
            // éligibles à répondre, une course entre eux est un cas réel à
            // couvrir, pas juste hypothétique.
            var claimed = await _db.TeacherStudentAccessRequests
                .Where(r => r.Id == id && r.Status == "pending" && r.Stage == "consent")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, "accepted")
                    .SetProperty(r => r.RespondedBy, me)
                    .SetProperty(r => r.RespondedAt, DateTime.UtcNow));
            if (claimed == 0) return Conflict(new { error = "Cette demande a déjà été traitée." });

            var existingLink = await _db.TeacherStudentLinks.FirstOrDefaultAsync(l =>
                l.TeacherId == request.TeacherId && l.StudentId == request.StudentId);
            if (existingLink != null)
            {
                existingLink.Status = "accepted";
                existingLink.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                _db.TeacherStudentLinks.Add(new TeacherStudentLink
                {
                    TeacherId = request.TeacherId,
                    StudentId = request.StudentId,
                    Status = "accepted",
                    InitiatedBy = request.TeacherId,
                });
            }

            await NotifyFinalDecisionAsync(request, accepted: true, notifyStudentAndParents: true);
            await _db.SaveChangesAsync();
        }

        return Ok(new { success = true });
    }

    /// <summary>
    /// Rejette une demande d'accès. Étape "institution" : rejet immédiat et
    /// définitif, l'élève et le parent ne sont jamais notifiés (ils n'ont
    /// jamais su que la demande existait). Étape "consent" : le refus de
    /// l'élève ou du parent est définitif  l'autre ne peut plus répondre et
    /// l'institution ne peut pas passer outre.
    /// </summary>
    [HttpPut("access-requests/{id:entityref}/reject")]
    public async Task<IActionResult> RejectAccessRequest([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherStudentAccessRequests) is not { } id) return NotFound();
        var me = User.GetUserId();
        var request = await _db.TeacherStudentAccessRequests
            .Include(r => r.Teacher).Include(r => r.Student).Include(r => r.Institution)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (request == null) return NotFound();
        if (request.Status != "pending") return Conflict(new { error = "Cette demande a déjà été traitée." });

        if (request.Stage == "institution")
        {
            var myInstitutionId = await MyInstitutionIdAsync(me);
            if (myInstitutionId == null || myInstitutionId != request.InstitutionId) return Forbid();

            var claimed = await _db.TeacherStudentAccessRequests
                .Where(r => r.Id == id && r.Status == "pending" && r.Stage == "institution")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, "rejected")
                    .SetProperty(r => r.RespondedBy, me)
                    .SetProperty(r => r.RespondedAt, DateTime.UtcNow));
            if (claimed == 0) return Conflict(new { error = "Cette demande a déjà été traitée." });

            // Filtre administratif non franchi : seul l'enseignant est informé.
            await NotifyFinalDecisionAsync(request, accepted: false, notifyStudentAndParents: false);
        }
        else // Stage == "consent"
        {
            if (!await CanGiveConsentAsync(request, me)) return Forbid();

            var claimed = await _db.TeacherStudentAccessRequests
                .Where(r => r.Id == id && r.Status == "pending" && r.Stage == "consent")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, "rejected")
                    .SetProperty(r => r.RespondedBy, me)
                    .SetProperty(r => r.RespondedAt, DateTime.UtcNow));
            if (claimed == 0) return Conflict(new { error = "Cette demande a déjà été traitée." });

            await NotifyFinalDecisionAsync(request, accepted: false, notifyStudentAndParents: true);
        }

        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    /// <summary>Étape "consent" uniquement : l'élève lui-même, ou un parent lié accepted. Jamais l'institution.</summary>
    private async Task<bool> CanGiveConsentAsync(TeacherStudentAccessRequest request, int userId)
    {
        if (request.StudentId == userId) return true;

        var isLinkedParent = await _db.ParentStudentLinks.AnyAsync(l =>
            l.ParentId == userId && l.StudentId == request.StudentId && l.Status == "accepted");
        return isLinkedParent;
    }

    /// <summary>Étape 2 qui démarre : prévenir l'élève et ses parents liés qu'une réponse leur revient.</summary>
    private async Task NotifyConsentStageStartedAsync(TeacherStudentAccessRequest request)
    {
        var teacherName = $"{request.Teacher!.FirstName} {request.Teacher.LastName}".Trim();
        var recipients = new List<int> { request.StudentId };
        recipients.AddRange(await _db.ParentStudentLinks.AsNoTracking()
            .Where(l => l.StudentId == request.StudentId && l.Status == "accepted")
            .Select(l => l.ParentId)
            .ToListAsync());

        // Passe par PublishAsync (ntfy + DB) plutôt qu'un Notifications.Add direct :
        // sans ça, aucun événement SSE n'était jamais émis pour cette étape.
        // En séquence (pas Task.WhenAll) : PublishAsync touche le DbContext scope
        // requête à chaque appel, non thread-safe pour des accès concurrents.
        foreach (var userId in recipients.Distinct())
        {
            // Lot 10.6 : dans la langue du destinataire (User.Locale).
            await _ntfy.PublishLocalizedAsync(_db,
                topic: $"winplus-user-{userId}",
                title: new("Demande de contact enseignant", "Teacher contact request"),
                message: new($"{teacherName} souhaite pouvoir vous contacter. Votre établissement a validé la demande, elle attend votre réponse.",
                             $"{teacherName} would like to be able to contact you. Your school has approved the request and it is waiting for your answer."),
                userId: userId,
                type: "access_request",
                relatedEntityType: "TeacherStudentAccessRequest",
                relatedEntityId: request.Id);
        }
    }

    /// <summary>
    /// Décision finale (acceptée ou rejetée) : notifie l'enseignant et
    /// l'institution systématiquement ; l'élève et ses parents liés seulement
    /// si <paramref name="notifyStudentAndParents"/> (jamais vrai pour un rejet
    /// à l'étape institution, puisqu'ils n'ont jamais été mis au courant).
    /// </summary>
    private async Task NotifyFinalDecisionAsync(TeacherStudentAccessRequest request, bool accepted, bool notifyStudentAndParents)
    {
        var studentName = $"{request.Student!.FirstName} {request.Student.LastName}".Trim();
        var institutionName = request.Institution?.Name ?? "l'établissement";

        var recipients = new List<int> { request.TeacherId };

        var institutionStaffIds = await _db.Users.AsNoTracking()
            .Where(u => u.Role == "institution" && u.InstitutionId == request.InstitutionId && !u.IsDeleted)
            .Select(u => u.Id)
            .ToListAsync();
        recipients.AddRange(institutionStaffIds);

        if (notifyStudentAndParents)
        {
            recipients.Add(request.StudentId);
            recipients.AddRange(await _db.ParentStudentLinks.AsNoTracking()
                .Where(l => l.StudentId == request.StudentId && l.Status == "accepted")
                .Select(l => l.ParentId)
                .ToListAsync());
        }

        // Lot 10.6 : dans la langue de chaque destinataire (User.Locale).
        var institutionNameEn = request.Institution?.Name ?? "the school";
        var title = accepted
            ? new LocalizedText("Demande de contact acceptée", "Contact request accepted")
            : new LocalizedText("Demande de contact refusée", "Contact request declined");
        var message = accepted
            ? new LocalizedText($"L'accès de contact entre l'enseignant et {studentName} ({institutionName}) a été accepté.",
                $"Contact between the teacher and {studentName} ({institutionNameEn}) has been accepted.")
            : new LocalizedText($"La demande de contact concernant {studentName} ({institutionName}) a été refusée.",
                $"The contact request about {studentName} ({institutionNameEn}) has been declined.");

        foreach (var userId in recipients.Distinct())
        {
            await _ntfy.PublishLocalizedAsync(_db,
                topic: $"winplus-user-{userId}",
                title: title,
                message: message,
                userId: userId,
                type: "access_request",
                relatedEntityType: "TeacherStudentAccessRequest",
                relatedEntityId: request.Id);
        }
    }
}
