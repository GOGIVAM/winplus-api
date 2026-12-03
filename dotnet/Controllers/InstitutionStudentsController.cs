using Backend.Utils;
using Backend.Services;
using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;

namespace Backend.Controllers;

public class ImportStudentRow
{
    public string? Name { get; set; }
    public string? Email { get; set; }
    public string? Level { get; set; }
    public string? Group { get; set; }
    public string? Matricule { get; set; }
    /// <summary>Parent à relier (03/12/2026) : repris sur l'invitation d'un élève sans compte.</summary>
    public string? ParentName { get; set; }
    public string? ParentPhone { get; set; }
}

public class ImportStudentsRequest
{
    public List<ImportStudentRow> Rows { get; set; } = new();
}

/// <summary>
/// Annuaire des élèves d'une institution (S5-2), import en masse et KPIs
/// consolidés (S5-1). Tous les chiffres proviennent des tables réelles.
///
/// GET  /api/institution/me
/// GET  /api/institution/{institutionId}/students
/// POST /api/institution/{institutionId}/students/import
/// GET  /api/institution/{institutionId}/kpis
/// GET  /api/institution/{institutionId}/subject-stats
/// POST /api/institution/{institutionId}/reports
/// </summary>
[ApiController]
[Route("api/institution")]
[Authorize]
public class InstitutionStudentsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<InstitutionStudentsController> _logger;
    private readonly IServiceScopeFactory _scopes;

    public InstitutionStudentsController(ApplicationDbContext db, ILogger<InstitutionStudentsController> logger, IServiceScopeFactory scopes)
    {
        _db = db;
        _logger = logger;
        _scopes = scopes;
    }

    /// <summary>
    /// Suivi 17.14 : chaque élève nouvellement rattaché est prévenu (liste
    /// in-app et ntfy) et invité à confirmer ou refuser le rattachement. Envoi
    /// hors requête (un import compte jusqu'à 5 000 lignes), dans son propre
    /// scope ; un échec d'envoi n'annule jamais l'import.
    /// </summary>
    private void NotifyNewAttachments(string institutionName, IReadOnlyList<int> studentIds)
    {
        if (studentIds.Count == 0) return;
        var scopes = _scopes;
        var logger = _logger;
        _ = Task.Run(async () =>
        {
            using var scope = scopes.CreateScope();
            var ntfy = scope.ServiceProvider.GetRequiredService<Backend.Services.INtfyService>();
            var db = scope.ServiceProvider.GetService<ApplicationDbContext>();
            foreach (var id in studentIds)
            {
                try
                {
                    // Lot 10.6 : dans la langue de l'élève (User.Locale).
                    await ntfy.PublishLocalizedAsync(db, $"winplus-user-{id}", new("Rattachement à un établissement", "Linked to a school"),
                        new($"L'établissement « {institutionName} » t'a ajouté(e) à ses élèves. Confirme ou refuse ce rattachement dans Mon réseau : " +
                            "tant que tu ne l'as pas accepté, l'établissement ne peut ni réserver, ni payer, ni attribuer de cours particulier pour toi.",
                            $"The school \"{institutionName}\" has added you to its students. Confirm or decline this link in My network: " +
                            "until you accept it, the school cannot book, pay for or assign private lessons for you."),
                        userId: id, type: "InstitutionAttachment", relatedEntityType: "Institution");
                }
                catch (Exception ex) { logger.LogWarning(ex, "Notification de rattachement non envoyée à l'élève {StudentId}", id); }
            }
        });
    }

    /// <summary>Institution rattachée au compte connecté (User.InstitutionId).</summary>
    [HttpGet("me")]
    public async Task<IActionResult> GetMine()
    {
        try
        {
            if (!User.HasRole("institution") && !User.IsAdmin())
                return NoContent();   // Réservé au compte établissement : même état vide qu'un compte non rattaché.

            var userId = User.GetUserId();
            var institutionId = await _db.Users
                .Where(u => u.Id == userId)
                .Select(u => u.InstitutionId)
                .FirstOrDefaultAsync();

            if (institutionId == null)
                return NoContent();   // Compte non rattaché : le frontend affiche son état vide.

            var institution = await _db.Institutions.AsNoTracking()
                .Where(i => i.Id == institutionId && !i.IsDeleted)
                .Select(i => new { i.Id, i.Name, i.Code, i.City, i.Country, i.Type })
                .FirstOrDefaultAsync();

            if (institution == null) return NoContent();

            return Ok(new { data = institution, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting own institution");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    private async Task<bool> CanAccessAsync(int institutionId)
    {
        var userId = User.GetUserId();
        var user = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Role, u.InstitutionId })
            .FirstOrDefaultAsync();

        if (user == null) return false;
        if (string.Equals(user.Role, "admin", StringComparison.OrdinalIgnoreCase)) return true;
        // Audit du 30/11 : les élèves et professeurs rattachés (même InstitutionId) lisaient les indicateurs de
        // direction et l'annuaire des élèves. Seul le compte de l'établissement gère son établissement.
        return string.Equals(user.Role, "institution", StringComparison.OrdinalIgnoreCase)
            && user.InstitutionId == institutionId;
    }

    /// <summary>Annuaire filtrable et paginé.</summary>
    [HttpGet("{institutionId:entityref}/students")]
    public async Task<IActionResult> GetStudents(
        [FromRoute(Name = "institutionId")] string institutionIdRef,
        [FromQuery] string? search,
        [FromQuery] string? level,
        [FromQuery] string? group,
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(institutionIdRef, db => db.Institutions) is not { } institutionId) return NotFound();
        try
        {
            if (!await CanAccessAsync(institutionId))
                return StatusCode(403, new { success = false, error = "Accès refusé à cette institution." });

            if (page < 1) page = 1;
            if (pageSize is < 1 or > 100) pageSize = 25;

            var query = _db.InstitutionStudents.AsNoTracking()
                .Where(s => s.InstitutionId == institutionId && s.Student != null && !s.Student.IsDeleted);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(s =>
                    (s.Student!.FirstName != null && s.Student.FirstName.ToLower().Contains(term)) ||
                    (s.Student!.LastName  != null && s.Student.LastName.ToLower().Contains(term)) ||
                    s.Student!.Email.ToLower().Contains(term) ||
                    (s.MatriculeNumber != null && s.MatriculeNumber.ToLower().Contains(term)));
            }

            if (!string.IsNullOrWhiteSpace(level) && level != "Tous")
            {
                // Lot 10.6 : en anglais, la liste des niveaux (filters.levels)
                // arrive traduite (« Upper Sixth ») ; le filtre retrouve la
                // valeur française enregistrée (« Terminale »).
                var index = HttpContext?.RequestServices.GetService<Backend.Services.Translation.IContentTranslationIndex>();
                var wanted = index == null
                    ? new List<string> { level.Trim().ToLowerInvariant() }
                    : (await index.GetAsync()).FrenchEquivalents(level).ToList();
                query = query.Where(s => s.Level != null && wanted.Contains(s.Level.ToLower()));
            }

            if (!string.IsNullOrWhiteSpace(group) && group != "Tous")
                query = query.Where(s => s.GroupName == group);

            if (string.Equals(status, "actifs", StringComparison.OrdinalIgnoreCase))
                query = query.Where(s => s.IsActive);
            else if (string.Equals(status, "inactifs", StringComparison.OrdinalIgnoreCase))
                query = query.Where(s => !s.IsActive);

            var total = await query.CountAsync();

            var items = await query
                .OrderBy(s => s.Student!.LastName).ThenBy(s => s.Student!.FirstName)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(s => new
                {
                    s.Id,
                    studentId = s.StudentId,
                    firstName = s.Student!.FirstName,
                    lastName  = s.Student.LastName,
                    email     = s.Student.Email,
                    avatarUrl = s.Student.AvatarUrl,
                    level     = s.Level ?? s.Student.Level,
                    group     = s.GroupName,
                    matricule = s.MatriculeNumber,
                    isActive  = s.IsActive,
                    // Suivi 17.14 : confirmation du rattachement par l'élève (tutorat).
                    confirmationStatus = s.ConfirmationStatus,
                    // Audit des accès du 28/11/2026 : l'import d'un simple e-mail
                    // donnait aussitôt la dernière connexion et la moyenne d'un
                    // élève. Ces données attendent l'accord de l'élève.
                    lastLoginAt = s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted ? s.Student.LastLoginAt : null,
                    avgScore  = s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted
                        ? _db.QuizAttempts
                            .Where(a => a.UserId == s.StudentId && a.IsCompleted)
                            .Average(a => (decimal?)a.Score)
                        : null
                })
                .ToListAsync();

            var levels = await _db.InstitutionStudents.AsNoTracking()
                .Where(s => s.InstitutionId == institutionId && s.Level != null)
                .Select(s => s.Level!).Distinct().OrderBy(l => l).ToListAsync();

            var groups = await _db.InstitutionStudents.AsNoTracking()
                .Where(s => s.InstitutionId == institutionId && s.GroupName != null)
                .Select(s => s.GroupName!).Distinct().OrderBy(g => g).ToListAsync();

            return Ok(new
            {
                data = items,
                total, page, pageSize,
                totalPages = (int)Math.Ceiling(total / (double)pageSize),
                filters = new { levels, groups },
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting institution students");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Import en masse. Le frontend parse le CSV et envoie les lignes ;
    /// seuls les emails correspondant à un compte existant sont rattachés,
    /// les autres sont renvoyés en erreur ligne à ligne.
    /// </summary>
    [HttpPost("{institutionId:entityref}/students/import")]
    public async Task<IActionResult> Import([FromRoute(Name = "institutionId")] string institutionIdRef, [FromBody] ImportStudentsRequest request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(institutionIdRef, db => db.Institutions) is not { } institutionId) return NotFound();
        try
        {
            if (!await CanAccessAsync(institutionId))
                return StatusCode(403, new { success = false, error = "Accès refusé à cette institution." });

            if (request.Rows.Count == 0)
                return BadRequest(new { success = false, error = "Fichier vide." });
            if (request.Rows.Count > 5000)
                return BadRequest(new { success = false, error = "5 000 lignes maximum par import." });

            var imported = 0;
            var updated = 0;
            var errors = new List<object>();
            var newlyAttached = new List<int>();
            // 03/12/2026 (étape 1.2) : un élève sans compte WinPlus (souvent sans e-mail) reçoit une invitation
            // nominative avec un code personnel, que l'établissement imprime et distribue.
            var invites = new List<InstitutionInvite>();
            var reservedCodes = new HashSet<string>();
            var me = User.GetUserId();
            var openInvites = (await _db.InstitutionInvites
                    .Where(i => i.InstitutionId == institutionId && i.IsActive && i.StudentUserId == null)
                    .ToListAsync())
                .GroupBy(i => (i.StudentName.ToLower(), (i.GroupName ?? "").ToLower()))
                .ToDictionary(g => g.Key, g => g.First());
            static string? Clean(string? v, int max) =>
                string.IsNullOrWhiteSpace(v) ? null : (v.Trim().Length > max ? v.Trim()[..max] : v.Trim());

            async Task<bool> InviteAsync(int line, ImportStudentRow row)
            {
                var name = Clean(row.Name, 150);
                if (name == null || name.Length < 2) return false;
                var group = Clean(row.Group, 150);
                var key = (name.ToLower(), (group ?? "").ToLower());
                if (!openInvites.TryGetValue(key, out var invite))
                {
                    var code = await InstitutionEnrollment.NewInviteCodeAsync(_db, reservedCodes);
                    reservedCodes.Add(code);
                    invite = new InstitutionInvite
                    {
                        InstitutionId = institutionId, Code = code, StudentName = name, GroupName = group,
                        CreatedByUserId = me,
                    };
                    _db.InstitutionInvites.Add(invite);
                    openInvites[key] = invite;
                }
                invite.Level = Clean(row.Level, 100) ?? invite.Level;
                invite.Matricule = Clean(row.Matricule, 50) ?? invite.Matricule;
                invite.ParentName = Clean(row.ParentName, 150) ?? invite.ParentName;
                invite.ParentPhone = Clean(row.ParentPhone, 30) ?? invite.ParentPhone;
                if (!invites.Contains(invite)) invites.Add(invite);
                return true;
            }

            // Comptes et rattachements existants lus en deux requêtes pour tout le fichier (avant : deux par ligne,
            // soit jusqu'à 10 000 requêtes pour un import de 5 000 lignes).
            var emails = request.Rows.Select(r => (r.Email ?? "").Trim().ToLowerInvariant())
                .Where(e => e.Length > 0 && e.Contains('@')).Distinct().ToList();
            var accountByEmail = (await _db.Users.AsNoTracking()
                    .Where(u => !u.IsDeleted && emails.Contains(u.Email.ToLower()))
                    .Select(u => new { u.Id, Email = u.Email.ToLower() })
                    .ToListAsync())
                .GroupBy(u => u.Email)
                .ToDictionary(g => g.Key, g => g.First().Id);
            var knownIds = accountByEmail.Values.Distinct().ToList();
            var linkByStudent = (await _db.InstitutionStudents
                    .Where(s => s.InstitutionId == institutionId && knownIds.Contains(s.StudentId))
                    .ToListAsync())
                .GroupBy(s => s.StudentId)
                .ToDictionary(g => g.Key, g => g.First());

            for (var i = 0; i < request.Rows.Count; i++)
            {
                var row = request.Rows[i];
                var email = (row.Email ?? "").Trim().ToLowerInvariant();

                int? studentId = email.Length > 0 && accountByEmail.TryGetValue(email, out var foundId) ? foundId : null;

                if (studentId == null)
                {
                    // Pas de compte (ou pas d'e-mail) : invitation nominative si le nom est connu.
                    if (await InviteAsync(i + 1, row)) continue;
                    errors.Add(new { line = i + 1, email = row.Email,
                        error = email.Length == 0 ? "Nom ou e-mail requis" : "Aucun compte WinPlus avec cet email ; indiquez le nom de l'élève pour lui créer un code" });
                    continue;
                }

                // Même e-mail deux fois dans le fichier : la ligne ajoutée plus
                // haut (pas encore enregistrée) est reprise, jamais dupliquée.
                var link = linkByStudent.GetValueOrDefault(studentId.Value);

                if (link == null)
                {
                    // Suivi 17.14 : rattachement en attente de la confirmation de l'élève.
                    var added = new InstitutionStudent
                    {
                        InstitutionId   = institutionId,
                        StudentId       = studentId.Value,
                        Level           = string.IsNullOrWhiteSpace(row.Level) ? null : row.Level!.Trim(),
                        GroupName       = string.IsNullOrWhiteSpace(row.Group) ? null : row.Group!.Trim(),
                        MatriculeNumber = string.IsNullOrWhiteSpace(row.Matricule) ? null : row.Matricule!.Trim(),
                        ConfirmationStatus = InstitutionAttachmentStatuses.Pending,
                    };
                    _db.InstitutionStudents.Add(added);
                    linkByStudent[studentId.Value] = added;
                    if (!newlyAttached.Contains(studentId.Value)) newlyAttached.Add(studentId.Value);
                    imported++;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(row.Level))     link.Level = row.Level!.Trim();
                    if (!string.IsNullOrWhiteSpace(row.Group))     link.GroupName = row.Group!.Trim();
                    if (!string.IsNullOrWhiteSpace(row.Matricule)) link.MatriculeNumber = row.Matricule!.Trim();
                    link.IsActive = true;
                    updated++;
                }
            }

            await _db.SaveChangesAsync();

            // Un rattachement réactivé garde la réponse déjà donnée par l'élève
            // (accepté ou refusé) : seul un nouveau rattachement est notifié.
            var institutionName = await _db.Institutions.AsNoTracking().Where(i => i.Id == institutionId)
                .Select(i => i.Name).FirstOrDefaultAsync() ?? "ton établissement";
            NotifyNewAttachments(institutionName, newlyAttached);

            return Ok(new
            {
                data = new
                {
                    imported, updated, rejected = errors.Count, errors, pendingConfirmation = newlyAttached.Count,
                    invited = invites.Count,
                    invites = invites.Select(v => new { v.Id, v.PublicId, v.Code, v.StudentName, v.GroupName, v.Level, v.Matricule }),
                },
                success = true,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error importing institution students");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>KPIs calculés : élèves actifs, licences, quiz de la semaine, réussite.</summary>
    [HttpGet("{institutionId:entityref}/kpis")]
    public async Task<IActionResult> GetKpis([FromRoute(Name = "institutionId")] string institutionIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(institutionIdRef, db => db.Institutions) is not { } institutionId) return NotFound();
        try
        {
            if (!await CanAccessAsync(institutionId))
                return StatusCode(403, new { success = false, error = "Accès refusé à cette institution." });

            var studentIds = await _db.InstitutionStudents.AsNoTracking()
                .Where(s => s.InstitutionId == institutionId && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted) // audit des accès du 28/11/2026
                .Select(s => s.StudentId)
                .ToListAsync();

            // 03/12/2026 (étape 1.4) : places réellement occupées dans la licence en vigueur (avant : tous les
            // rattachements actifs, y compris en attente ou refusés, d'où un chiffre différent de l'écran Licence).
            var now = DateTime.UtcNow;
            var current = await Backend.Services.Entitlements.InstitutionLicenseService.For(_db, HttpContext?.RequestServices)
                .CurrentAsync(institutionId, now);
            var licensesUsed = current == null ? 0
                : current.Seats.Count(s => s.ReleasedAt == null && s.Kind == SeatKinds.Student);

            // Élèves actifs : connectés ou ayant terminé un quiz dans les 30 derniers jours (avant, le site
            // affichait le nombre d'inscrits sous ce nom).
            var since30 = now.AddDays(-30);
            var activeByLogin = await _db.Users.AsNoTracking()
                .Where(u => studentIds.Contains(u.Id) && u.LastLoginAt >= since30).Select(u => u.Id).ToListAsync();
            var activeByQuiz = await _db.QuizAttempts.AsNoTracking()
                .Where(a => studentIds.Contains(a.UserId) && a.IsCompleted && a.CompletedAt >= since30)
                .Select(a => a.UserId).Distinct().ToListAsync();
            var activeStudents = activeByLogin.Union(activeByQuiz).Count();

            var since24h = DateTime.UtcNow.AddDays(-1);
            var activeToday = await _db.Users
                .CountAsync(u => studentIds.Contains(u.Id) && u.LastLoginAt >= since24h);

            var weekStart = DateTime.UtcNow.Date.AddDays(-7);
            var quizThisWeek = await _db.QuizAttempts
                .CountAsync(a => studentIds.Contains(a.UserId) && a.IsCompleted && a.CompletedAt >= weekStart);

            var scores = await _db.QuizAttempts.AsNoTracking()
                .Where(a => studentIds.Contains(a.UserId) && a.IsCompleted)
                .Select(a => a.Score)
                .ToListAsync();

            return Ok(new
            {
                data = new
                {
                    studentsTotal   = studentIds.Count,
                    activeStudents,
                    engagementRate  = studentIds.Count == 0 ? (int?)null : (int)Math.Round(activeStudents * 100d / studentIds.Count),
                    licensesUsed,
                    activeToday,
                    quizThisWeek,
                    avgSuccessRate  = scores.Count == 0 ? (int?)null : (int)Math.Round(scores.Count(s => s >= 50) * 100d / scores.Count),
                    avgScore        = scores.Count == 0 ? (int?)null : (int)Math.Round(scores.Average())
                },
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting institution KPIs");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>Matières les plus travaillées, mesurées sur les sessions d'étude.</summary>
    [HttpGet("{institutionId:entityref}/subject-stats")]
    public async Task<IActionResult> GetSubjectStats([FromRoute(Name = "institutionId")] string institutionIdRef, [FromQuery] int top = 6)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(institutionIdRef, db => db.Institutions) is not { } institutionId) return NotFound();
        try
        {
            if (!await CanAccessAsync(institutionId))
                return StatusCode(403, new { success = false, error = "Accès refusé à cette institution." });

            if (top is < 1 or > 20) top = 6;

            var studentIds = await _db.InstitutionStudents.AsNoTracking()
                .Where(s => s.InstitutionId == institutionId && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted) // audit des accès du 28/11/2026
                .Select(s => s.StudentId)
                .ToListAsync();

            var stats = await _db.StudySessions.AsNoTracking()
                .Where(s => studentIds.Contains(s.UserId) && s.Subject != null)
                .GroupBy(s => s.Subject!.Title)
                .Select(g => new { subject = g.Key, sessions = g.Count(), minutes = g.Sum(x => x.Duration) })
                .OrderByDescending(x => x.sessions)
                .Take(top)
                .ToListAsync();

            return Ok(new { data = stats, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting institution subject stats");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Génère les données d'un rapport (global, par groupe, individuel, à risque).
    /// Le rendu PDF est fait côté client à partir de ces données réelles.
    /// </summary>
    [HttpPost("{institutionId:entityref}/reports")]
    public async Task<IActionResult> GenerateReport(
        [FromRoute(Name = "institutionId")] string institutionIdRef,
        [FromQuery] string type = "global",
        [FromQuery] int period = 30,
        [FromQuery] int? studentId = null)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(institutionIdRef, db => db.Institutions) is not { } institutionId) return NotFound();
        try
        {
            if (!await CanAccessAsync(institutionId))
                return StatusCode(403, new { success = false, error = "Accès refusé à cette institution." });

            var days = period is 7 or 30 or 90 or 365 ? period : 30;
            var since = DateTime.UtcNow.Date.AddDays(-days);

            // Audit des accès du 28/11/2026 : rapports sur les seuls élèves confirmés.
            var links = await _db.InstitutionStudents.AsNoTracking()
                .Where(s => s.InstitutionId == institutionId && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted)
                .Select(s => new { s.StudentId, s.GroupName, s.Level })
                .ToListAsync();

            var studentIds = links.Select(l => l.StudentId).ToList();

            var attempts = await _db.QuizAttempts.AsNoTracking()
                .Where(a => studentIds.Contains(a.UserId) && a.IsCompleted && a.CompletedAt >= since)
                .Select(a => new { a.UserId, a.Score })
                .ToListAsync();

            object payload;

            switch (type)
            {
                case "group":
                    payload = links
                        .GroupBy(l => l.GroupName ?? "Sans groupe")
                        .Select(g =>
                        {
                            var ids = g.Select(x => x.StudentId).ToHashSet();
                            var slice = attempts.Where(a => ids.Contains(a.UserId)).ToList();
                            return new
                            {
                                group    = g.Key,
                                students = g.Count(),
                                quizzes  = slice.Count,
                                avgScore = slice.Count == 0 ? (int?)null : (int)Math.Round(slice.Average(x => x.Score))
                            };
                        })
                        .OrderBy(x => x.group)
                        .ToList();
                    break;

                case "individual":
                    if (studentId == null)
                        return BadRequest(new { success = false, error = "studentId requis pour un rapport individuel." });
                    if (!studentIds.Contains(studentId.Value))
                        return NotFound(new { success = false, error = "Élève non rattaché à cette institution." });

                    var slice2 = attempts.Where(a => a.UserId == studentId.Value).ToList();
                    var student = await _db.Users.AsNoTracking()
                        .Where(u => u.Id == studentId)
                        .Select(u => new { u.FirstName, u.LastName, u.Email, u.Level })
                        .FirstOrDefaultAsync();

                    payload = new
                    {
                        student,
                        quizzes  = slice2.Count,
                        avgScore = slice2.Count == 0 ? (int?)null : (int)Math.Round(slice2.Average(x => x.Score)),
                        studyMinutes = await _db.StudySessions
                            .Where(s => s.UserId == studentId && s.CreatedAt >= since)
                            .SumAsync(s => (int?)s.Duration) ?? 0
                    };
                    break;

                case "at-risk":
                    payload = attempts
                        .GroupBy(a => a.UserId)
                        .Select(g => new { userId = g.Key, avg = g.Average(x => x.Score), quizzes = g.Count() })
                        .Where(x => x.avg < 55)
                        .OrderBy(x => x.avg)
                        .Join(_db.Users.AsNoTracking(), x => x.userId, u => u.Id, (x, u) => new
                        {
                            studentId = u.Id,
                            firstName = u.FirstName,
                            lastName  = u.LastName,
                            level     = u.Level,
                            avgScore  = (int)Math.Round(x.avg),
                            quizzes   = x.quizzes
                        })
                        .ToList();
                    break;

                default:
                    payload = new
                    {
                        studentsTotal = studentIds.Count,
                        quizzes       = attempts.Count,
                        avgScore      = attempts.Count == 0 ? (int?)null : (int)Math.Round(attempts.Average(a => a.Score)),
                        successRate   = attempts.Count == 0 ? (int?)null : (int)Math.Round(attempts.Count(a => a.Score >= 50) * 100d / attempts.Count)
                    };
                    break;
            }

            return Ok(new
            {
                data = new
                {
                    type,
                    periodDays  = days,
                    generatedAt = DateTime.UtcNow,
                    report      = payload
                },
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating institution report");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }
}
