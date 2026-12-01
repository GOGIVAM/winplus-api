using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services;

using Backend.Utils;

namespace Backend.Controllers;

public class UpsertTeacherClassRequest
{
    public string? Name { get; set; }
    public string? Level { get; set; }
    public string? AcademicYear { get; set; }
    public string? Description { get; set; }
}

public class AddClassStudentRequest
{
    public int? StudentId { get; set; }
    public string? Email { get; set; }
}

public class AssignClassContentRequest
{
    public int SubjectId { get; set; }
}

/// <summary>
/// Gestion des classes d'un enseignant (S4-4).
/// POST   /api/teacher/classes
/// PATCH  /api/teacher/classes/{id}
/// DELETE /api/teacher/classes/{id}
/// GET    /api/teacher/classes/{id}/students
/// POST   /api/teacher/classes/{id}/students
/// DELETE /api/teacher/classes/{id}/students/{studentId}
/// </summary>
[ApiController]
[Route("api/teacher/classes")]
[Authorize(Roles = "teacher,admin")] // audit des accès du 28/11/2026 : tout compte créait une classe et y ajoutait n'importe qui
public class TeacherClassesController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<TeacherClassesController> _logger;
    private readonly ITeacherService _teacherService;
    private readonly INtfyService _ntfy;
    private readonly IWalletService _wallet;

    public TeacherClassesController(ApplicationDbContext db, ILogger<TeacherClassesController> logger, ITeacherService teacherService, INtfyService ntfy, IWalletService wallet)
    {
        _wallet = wallet;
        _db = db;
        _logger = logger;
        _teacherService = teacherService;
        _ntfy = ntfy;
    }

    /// <summary>
    /// Liste des classes du professeur. Absent jusqu'ici  le frontend
    /// (teacherExtraService.getClasses → GET /api/teacher/classes)
    /// l'appelait déjà, mais "Mes classes" ne pouvait jamais rien afficher
    /// (404 silencieux). Corrigé ici.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool includeInactive = false)
    {
        try
        {
            var teacherId = User.GetUserId();
            var classes = await _db.TeacherClasses.AsNoTracking()
                .Where(c => c.TeacherId == teacherId && (c.IsActive || includeInactive))
                .OrderByDescending(c => c.IsActive).ThenByDescending(c => c.CreatedAt)
                .Select(c => new { c.Id, c.PublicId, c.Name, c.Level, c.AcademicYear, c.Description, c.StudentCount, c.CreatedAt, c.IsActive })
                .ToListAsync();

            // Indicateurs affichés sur la carte : moyenne de classe (même règle que
            // GetStudents : moyenne des moyennes individuelles) et copies à corriger.
            var classIds = classes.Select(c => c.Id).ToList();
            var roster = await _db.TeacherClassStudents.AsNoTracking()
                .Where(cs => classIds.Contains(cs.TeacherClassId))
                .Select(cs => new { cs.TeacherClassId, cs.StudentId })
                .ToListAsync();
            var rosterStudentIds = roster.Select(r => r.StudentId).Distinct().ToList();
            var studentAvg = (await _db.QuizAttempts.AsNoTracking()
                    .Where(a => rosterStudentIds.Contains(a.UserId) && a.IsCompleted)
                    .GroupBy(a => a.UserId)
                    .Select(g => new { UserId = g.Key, Avg = g.Average(a => (double)a.Score) })
                    .ToListAsync())
                .ToDictionary(x => x.UserId, x => x.Avg);
            var pendingByClass = await _db.Submissions.AsNoTracking()
                .Where(s => classIds.Contains(s.Assignment!.TeacherClassId) && (s.Status == "pending" || s.Status == "draft"))
                .GroupBy(s => s.Assignment!.TeacherClassId)
                .Select(g => new { ClassId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.ClassId, x => x.Count);

            var result = classes.Select(c =>
            {
                var avgs = roster.Where(r => r.TeacherClassId == c.Id && studentAvg.ContainsKey(r.StudentId))
                    .Select(r => studentAvg[r.StudentId]).ToList();
                return new
                {
                    c.Id, c.Name, c.Level, c.AcademicYear, c.Description, c.StudentCount, c.CreatedAt, c.IsActive,
                    classAverage = avgs.Count == 0 ? (int?)null : (int)Math.Round(avgs.Average()),
                    pendingCount = pendingByClass.TryGetValue(c.Id, out var n) ? n : 0,
                };
            }).ToList();
            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing teacher classes");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] UpsertTeacherClassRequest request)
    {
        try
        {
            var name = (request.Name ?? "").Trim();
            if (name.Length is < 2 or > 150)
                return BadRequest(new { success = false, error = "Le nom de la classe doit contenir entre 2 et 150 caractères." });
            if (string.IsNullOrWhiteSpace(request.Level))
                return BadRequest(new { success = false, error = "Le niveau est obligatoire." });
            if (string.IsNullOrWhiteSpace(request.AcademicYear))
                return BadRequest(new { success = false, error = "L'année académique est obligatoire." });
            if (request.Description != null && request.Description.Length > 300)
                return BadRequest(new { success = false, error = "La description ne peut pas dépasser 300 caractères." });

            var teacherId = User.GetUserId();

            var duplicate = await _db.TeacherClasses
                .AnyAsync(c => c.TeacherId == teacherId && c.IsActive && c.Name == name);
            if (duplicate)
                return BadRequest(new { success = false, error = "Vous avez déjà une classe portant ce nom." });

            // Lot 9.7b : droit teacher.max_classes (classes actives), siège
            // enseignant de licence compris, appliqué côté serveur.
            var ent = await HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IEntitlementService>().GetAsync(teacherId);
            var activeClasses = await _db.TeacherClasses.CountAsync(c => c.TeacherId == teacherId && c.IsActive);
            if (!ent.AllowsOneMore(Backend.Services.Entitlements.EntitlementCatalog.TeacherMaxClasses, activeClasses))
                return StatusCode(403, new
                {
                    success = false,
                    code = "classes_limit",
                    error = $"Votre plan permet {ent.Int(Backend.Services.Entitlements.EntitlementCatalog.TeacherMaxClasses)} classe(s) active(s). Archivez une classe ou passez à un plan supérieur.",
                });

            var klass = new TeacherClass
            {
                TeacherId    = teacherId,
                Name         = name,
                Level        = string.IsNullOrWhiteSpace(request.Level) ? null : request.Level!.Trim(),
                AcademicYear = string.IsNullOrWhiteSpace(request.AcademicYear) ? null : request.AcademicYear!.Trim(),
                Description  = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description!.Trim()
            };

            _db.TeacherClasses.Add(klass);
            await _db.SaveChangesAsync();

            return Ok(new
            {
                data = new { klass.Id, klass.PublicId, klass.Name, klass.Level, klass.AcademicYear, klass.Description, klass.StudentCount, klass.CreatedAt },
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating teacher class");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    [HttpPatch("{id:entityref}")]
    public async Task<IActionResult> Update([FromRoute(Name = "id")] string idRef, [FromBody] UpsertTeacherClassRequest request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherClasses) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var klass = await _db.TeacherClasses.FirstOrDefaultAsync(c => c.Id == id && c.TeacherId == teacherId);
            if (klass == null) return NotFound(new { success = false, error = "Classe introuvable." });

            if (request.Name != null)
            {
                var name = request.Name.Trim();
                if (name.Length is < 2 or > 150)
                    return BadRequest(new { success = false, error = "Nom de classe invalide." });
                klass.Name = name;
            }
            if (request.Level != null) klass.Level = request.Level.Trim();
            if (request.AcademicYear != null) klass.AcademicYear = request.AcademicYear.Trim();
            if (request.Description != null)
            {
                if (request.Description.Length > 300)
                    return BadRequest(new { success = false, error = "La description ne peut pas dépasser 300 caractères." });
                klass.Description = request.Description.Trim();
            }

            klass.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            return Ok(new { data = new { klass.Id, klass.PublicId, klass.Name, klass.Level, klass.AcademicYear, klass.Description, klass.StudentCount }, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating teacher class {Id}", id);
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>Désactive (archive) une classe sans la supprimer  réversible, garde ses élèves et son historique.</summary>
    [HttpPatch("{id:entityref}/deactivate")]
    public async Task<IActionResult> Deactivate([FromRoute(Name = "id")] string idRef, [FromQuery] bool reactivate = false)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherClasses) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var klass = await _db.TeacherClasses.FirstOrDefaultAsync(c => c.Id == id && c.TeacherId == teacherId);
            if (klass == null) return NotFound(new { success = false, error = "Classe introuvable." });

            klass.IsActive = reactivate;
            klass.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return Ok(new { data = new { klass.Id, klass.PublicId, klass.IsActive }, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deactivating teacher class {Id}", id);
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>Supprime définitivement une classe  uniquement si elle ne contient aucun élève (US-CLA-01).</summary>
    [HttpDelete("{id:entityref}")]
    public async Task<IActionResult> Delete([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherClasses) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var klass = await _db.TeacherClasses.FirstOrDefaultAsync(c => c.Id == id && c.TeacherId == teacherId);
            if (klass == null) return NoContent();

            var hasStudents = await _db.TeacherClassStudents.AnyAsync(cs => cs.TeacherClassId == id);
            if (hasStudents)
                return BadRequest(new { success = false, error = "Cette classe contient des élèves : retirez-les d'abord, ou désactivez la classe au lieu de la supprimer." });

            _db.TeacherClasses.Remove(klass);
            await _db.SaveChangesAsync();
            return NoContent();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting teacher class {Id}", id);
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>Élèves de la classe, avec leur score moyen réel.</summary>
    [HttpGet("{id:entityref}/students")]
    public async Task<IActionResult> GetStudents([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherClasses) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var owns = await _db.TeacherClasses.AnyAsync(c => c.Id == id && c.TeacherId == teacherId);
            if (!owns) return StatusCode(403, new { success = false, error = "Classe non autorisée." });

            var roster = await _db.TeacherClassStudents.AsNoTracking()
                .Where(cs => cs.TeacherClassId == id)
                .OrderBy(cs => cs.Student!.LastName)
                .Select(cs => new
                {
                    studentId = cs.StudentId,
                    studentPublicId = cs.Student!.PublicId, // plan UUID, lot 2b-2
                    firstName = cs.Student!.FirstName,
                    lastName  = cs.Student.LastName,
                    email     = cs.Student.Email,
                    level     = cs.Student.Level,
                    avatarUrl = cs.Student.AvatarUrl,
                    addedAt   = cs.AddedAt,
                })
                .ToListAsync();

            var studentIds = roster.Select(r => r.studentId).ToList();
            var attemptsByStudent = await _db.QuizAttempts.AsNoTracking()
                .Where(a => studentIds.Contains(a.UserId) && a.IsCompleted)
                .OrderBy(a => a.StartedAt)
                .Select(a => new { a.UserId, a.Score, a.StartedAt })
                .ToListAsync();
            var grouped = attemptsByStudent.GroupBy(a => a.UserId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.StartedAt).ToList());

            // Tendance (US-CLA-03) : moyenne de la 2e moitié des tentatives vs
            // la 1ère moitié  nécessite au moins 4 tentatives pour être
            // significatif, sinon "stable" par défaut (pas assez de données).
            static string ComputeTrend(List<decimal> scores)
            {
                if (scores.Count < 4) return "stable";
                var mid = scores.Count / 2;
                var older = scores.Take(mid).Average();
                var recent = scores.Skip(mid).Average();
                if (recent - older >= 5) return "up";
                if (older - recent >= 5) return "down";
                return "stable";
            }

            var students = roster.Select(r =>
            {
                grouped.TryGetValue(r.studentId, out var attempts);
                var scores = attempts?.Select(a => a.Score).ToList() ?? new List<decimal>();
                return new
                {
                    r.studentId, r.studentPublicId, r.firstName, r.lastName, r.email, r.level, r.avatarUrl, r.addedAt,
                    avgScore = scores.Count > 0 ? (decimal?)Math.Round(scores.Average(), 1) : null,
                    attemptCount = scores.Count,
                    trend = ComputeTrend(scores),
                };
            }).ToList();

            var classAvg = students.Where(s => s.avgScore.HasValue).Select(s => (double)s.avgScore!.Value).ToList();

            return Ok(new
            {
                data = students,
                classAverage = classAvg.Count == 0 ? (int?)null : (int)Math.Round(classAvg.Average()),
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting class students {Id}", id);
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>Fiche détaillée d'un élève de la classe : historique de ses tentatives de quiz (US-CLA-03).</summary>
    [HttpGet("{id:entityref}/students/{studentId:entityref}/attempts")]
    public async Task<IActionResult> GetStudentAttempts([FromRoute(Name = "id")] string idRef, [FromRoute(Name = "studentId")] string studentIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherClasses) is not { } id) return NotFound();
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(studentIdRef) is not { } studentId) return NotFound();
        var teacherId = User.GetUserId();
        var isMember = await _db.TeacherClassStudents
            .AnyAsync(cs => cs.TeacherClassId == id && cs.StudentId == studentId
                && cs.TeacherClass!.TeacherId == teacherId);
        if (!isMember) return StatusCode(403, new { success = false, error = "Élève non trouvé dans cette classe." });

        var attempts = await _db.QuizAttempts.AsNoTracking()
            .Where(a => a.UserId == studentId && a.IsCompleted)
            .OrderByDescending(a => a.StartedAt)
            .Take(50)
            .Select(a => new { a.Id, a.QuizId, a.Score, a.CorrectAnswers, a.Passed, a.StartedAt })
            .ToListAsync();

        var quizIds = attempts.Select(a => a.QuizId).Distinct().ToList();
        var quizTitles = await _db.Quizzes.AsNoTracking()
            .Where(q => quizIds.Contains(q.Id)).ToDictionaryAsync(q => q.Id, q => q.Title);

        var result = attempts.Select(a => new
        {
            a.Id, a.QuizId,
            quizTitle = quizTitles.GetValueOrDefault(a.QuizId),
            a.Score, a.CorrectAnswers, a.Passed, a.StartedAt,
        });

        return Ok(new { data = result, success = true });
    }

    [HttpPost("{id:entityref}/students")]
    public async Task<IActionResult> AddStudent([FromRoute(Name = "id")] string idRef, [FromBody] AddClassStudentRequest request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherClasses) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var klass = await _db.TeacherClasses.FirstOrDefaultAsync(c => c.Id == id && c.TeacherId == teacherId);
            if (klass == null) return StatusCode(403, new { success = false, error = "Classe non autorisée." });

            int? studentId = request.StudentId;
            if (studentId == null && !string.IsNullOrWhiteSpace(request.Email))
            {
                var email = request.Email.Trim().ToLowerInvariant();
                studentId = await _db.Users
                    .Where(u => u.Email.ToLower() == email && !u.IsDeleted)
                    .Select(u => (int?)u.Id)
                    .FirstOrDefaultAsync();
                if (studentId == null)
                    return NotFound(new { success = false, error = "Aucun compte WinPlus avec cet email." });
            }

            if (studentId == null)
                return BadRequest(new { success = false, error = "studentId ou email requis." });

            // Audit des accès du 28/11/2026 : n'importe quel compte (identifiant
            // séquentiel ou e-mail) entrait dans la classe sans aucun accord,
            // ce qui ouvrait sa fiche, ses notes et la messagerie privée.
            // Seul un élève déjà lié au professeur peut être ajouté : lien
            // professeur-élève accepté, ou élève confirmé d'un établissement
            // auquel le professeur est affilié.
            var targetId = studentId.Value;
            var isStudent = await _db.Users.AnyAsync(u => u.Id == targetId && !u.IsDeleted && u.Role == "student");
            var linked = isStudent && (
                await _db.TeacherStudentLinks.AnyAsync(l => l.TeacherId == teacherId && l.StudentId == targetId && l.Status == "accepted")
                || await _db.InstitutionStudents.AnyAsync(s => s.StudentId == targetId && s.IsActive
                       && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted
                       && _db.InstitutionTeacherLinks.Any(l => l.InstitutionId == s.InstitutionId && l.TeacherId == teacherId && l.Status == "accepted")));
            if (!linked)
            {
                var msg = "Cet élève doit d'abord accepter votre demande de liaison avant d'être ajouté à une classe.";
                return StatusCode(403, new { success = false, code = "lien_requis", error = msg, message = msg });
            }

            var already = await _db.TeacherClassStudents
                .AnyAsync(cs => cs.TeacherClassId == id && cs.StudentId == studentId);
            if (!already)
            {
                // Lot 9.7b : droit teacher.max_students_per_class.
                var ent = await HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IEntitlementService>().GetAsync(teacherId);
                var members = await _db.TeacherClassStudents.CountAsync(cs => cs.TeacherClassId == id);
                if (!ent.AllowsOneMore(Backend.Services.Entitlements.EntitlementCatalog.TeacherMaxStudentsPerClass, members))
                    return StatusCode(403, new
                    {
                        success = false,
                        code = "class_students_limit",
                        error = $"Votre plan permet {ent.Int(Backend.Services.Entitlements.EntitlementCatalog.TeacherMaxStudentsPerClass)} élèves par classe. Passez à un plan supérieur pour en ajouter.",
                    });
                _db.TeacherClassStudents.Add(new TeacherClassStudent { TeacherClassId = id, StudentId = studentId.Value });
                await _db.SaveChangesAsync();

                var teacherName = await _db.Users.Where(u => u.Id == teacherId)
                    .Select(u => $"{u.FirstName} {u.LastName}".Trim()).FirstOrDefaultAsync();
                // Lot 10.6 : dans la langue de l'élève (User.Locale).
                await _ntfy.PublishLocalizedAsync(_db, $"winplus-user-{studentId.Value}", new("Ajouté(e) à une classe", "Added to a class"),
                    new($"{teacherName ?? "Ton professeur"} t'a ajouté(e) à la classe « {klass.Name} ».",
                        $"{teacherName ?? "Your teacher"} has added you to the class \"{klass.Name}\"."),
                    userId: studentId.Value, type: "TeacherClass");
            }

            klass.StudentCount = await _db.TeacherClassStudents.CountAsync(cs => cs.TeacherClassId == id);
            klass.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            return Ok(new { data = new { studentId, klass.StudentCount, alreadyMember = already }, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding student to class {Id}", id);
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    [HttpDelete("{id:entityref}/students/{studentId:entityref}")]
    public async Task<IActionResult> RemoveStudent([FromRoute(Name = "id")] string idRef, [FromRoute(Name = "studentId")] string studentIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherClasses) is not { } id) return NotFound();
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(studentIdRef) is not { } studentId) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var klass = await _db.TeacherClasses.FirstOrDefaultAsync(c => c.Id == id && c.TeacherId == teacherId);
            if (klass == null) return StatusCode(403, new { success = false, error = "Classe non autorisée." });

            var link = await _db.TeacherClassStudents
                .FirstOrDefaultAsync(cs => cs.TeacherClassId == id && cs.StudentId == studentId);
            if (link != null)
            {
                _db.TeacherClassStudents.Remove(link);
                await _db.SaveChangesAsync();
            }

            klass.StudentCount = await _db.TeacherClassStudents.CountAsync(cs => cs.TeacherClassId == id);
            klass.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            return NoContent();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing student from class {Id}", id);
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    // ── Contenu assigné à la classe (Module 2, US-CAT-04) ─────────────────

    [HttpGet("{id:entityref}/content")]
    public async Task<IActionResult> GetAssignedContent([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherClasses) is not { } id) return NotFound();
        var teacherId = User.GetUserId();
        var klass = await _db.TeacherClasses.FirstOrDefaultAsync(c => c.Id == id && c.TeacherId == teacherId);
        if (klass == null) return StatusCode(403, new { success = false, error = "Classe non autorisée." });

        var items = await _db.TeacherClassContents
            .AsNoTracking()
            .Where(tcc => tcc.TeacherClassId == id)
            .OrderByDescending(tcc => tcc.AssignedAt)
            .Select(tcc => new
            {
                tcc.Id,
                tcc.SubjectId,
                subjectTitle = tcc.Subject != null ? tcc.Subject.Title : null,
                tcc.PriceChargedXaf,
                tcc.AssignedAt,
            })
            .ToListAsync();

        return Ok(new { data = items, success = true });
    }

    /// <summary>
    /// Assigne un contenu du catalogue à la classe : tous les élèves y
    /// accèdent ensuite sans payer individuellement (voir
    /// SubjectsController.ResolveAccessibleExamAsync, qui vérifie
    /// désormais aussi TeacherClassContent). Le montant est débité une
    /// seule fois au professeur si le contenu n'est pas déjà gratuit,
    /// déjà acheté, ou déjà publié par lui-même.
    ///
    /// Lot 2 : le montant est débité dans le journal de portefeuille, sous
    /// verrou ; une assignation est refusée (402) si le solde ne la couvre pas.
    /// </summary>
    [HttpPost("{id:entityref}/content")]
    public async Task<IActionResult> AssignContent([FromRoute(Name = "id")] string idRef, [FromBody] AssignClassContentRequest request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherClasses) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var klass = await _db.TeacherClasses.FirstOrDefaultAsync(c => c.Id == id && c.TeacherId == teacherId);
            if (klass == null) return StatusCode(403, new { success = false, error = "Classe non autorisée." });

            var subject = await _db.Subjects.FirstOrDefaultAsync(s => s.Id == request.SubjectId && !s.IsDeleted);
            if (subject == null) return NotFound(new { success = false, error = "Contenu introuvable." });

            var already = await _db.TeacherClassContents
                .AnyAsync(tcc => tcc.TeacherClassId == id && tcc.SubjectId == subject.Id);
            if (already)
                return Conflict(new { success = false, error = "Ce contenu est déjà assigné à cette classe." });

            var alreadyOwnedByTeacher = subject.Price <= 0
                || subject.AuthorUserId == teacherId
                || await _db.OrderItems.AnyAsync(oi => oi.SubjectId == subject.Id
                    && oi.Order.UserId == teacherId
                    && PaidOrderStatus.All.Contains(oi.Order.Status.ToLower()));

            var priceCharged = alreadyOwnedByTeacher ? 0m : RevenueSplit.Xaf(subject.Price);

            // Lot 2, Module 1 : l'assignation facturée passe par le journal,
            // sous le verrou du portefeuille et dans une transaction. Le solde
            // était auparavant lu puis l'assignation enregistrée sans aucune
            // protection : deux assignations simultanées pouvaient engager
            // deux fois le même solde.
            TeacherClassContent assignment;
            try
            {
                assignment = await _wallet.RunLockedAsync(teacherId, async () =>
                {
                    if (priceCharged > 0)
                    {
                        var available = await _wallet.GetAvailableAsync(teacherId);
                        if (available < priceCharged)
                            throw new InsufficientWalletBalanceException(Math.Max(0, available), priceCharged);
                    }

                    var created = new TeacherClassContent
                    {
                        TeacherClassId = id,
                        SubjectId = subject.Id,
                        AssignedByUserId = teacherId,
                        PriceChargedXaf = priceCharged,
                    };
                    _db.TeacherClassContents.Add(created);
                    await _db.SaveChangesAsync();

                    if (priceCharged > 0)
                        await _wallet.DebitAsync(new WalletEntry(teacherId, WalletEntryTypes.ClassAssignment, priceCharged,
                            WalletService.ClassAssignmentKey(created.Id), $"Assignation classe : {subject.Title}",
                            "TeacherClassContent", created.Id));
                    return created;
                });
            }
            catch (InsufficientWalletBalanceException ex)
            {
                return StatusCode(402, new
                {
                    success = false,
                    error = ex.Message,
                    balanceXaf = ex.AvailableXaf,
                    requiredXaf = ex.RequiredXaf,
                });
            }

            _logger.LogInformation("Professeur {TeacherId} a assigné le contenu {SubjectId} à la classe {ClassId} ({Price} XAF)",
                teacherId, subject.Id, id, priceCharged);

            return Ok(new { data = new { assignment.Id, assignment.PublicId, priceCharged }, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error assigning content to class {Id}", id);
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    [HttpDelete("{id:entityref}/content/{contentId:entityref}")]
    public async Task<IActionResult> UnassignContent([FromRoute(Name = "id")] string idRef, [FromRoute(Name = "contentId")] string contentIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TeacherClasses) is not { } id) return NotFound();
        if (await HttpContext.ResolveRefAsync(contentIdRef, db => db.TeacherClassContents) is not { } contentId) return NotFound();
        var teacherId = User.GetUserId();
        var klass = await _db.TeacherClasses.FirstOrDefaultAsync(c => c.Id == id && c.TeacherId == teacherId);
        if (klass == null) return StatusCode(403, new { success = false, error = "Classe non autorisée." });

        var link = await _db.TeacherClassContents.FirstOrDefaultAsync(tcc => tcc.Id == contentId && tcc.TeacherClassId == id);
        if (link != null)
        {
            _db.TeacherClassContents.Remove(link);
            await _db.SaveChangesAsync();

            // Lot 2 : l'ancien solde, recalculé depuis les assignations encore
            // présentes, recréditait implicitement le prix d'une assignation
            // retirée. Ce comportement est conservé tel quel (point non tranché
            // par le suivi, signalé), mais par une contre-passation explicite
            // dans le journal au lieu d'une disparition silencieuse.
            if (link.PriceChargedXaf > 0)
            {
                var debit = await _wallet.FindByKeyAsync(WalletService.ClassAssignmentKey(link.Id));
                if (debit != null)
                    await _wallet.ReverseAsync(debit.Id, "Assignation de classe retirée : montant recrédité", teacherId);
            }
        }
        return NoContent();
    }
}
