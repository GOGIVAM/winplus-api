using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Authorization;
using Backend.Extensions;
using Backend.Services;
using Backend.Models.Entities;
using Backend.Models.DTOs;
using Backend.Data;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Backend.Utils;
using Backend.Services.Translation;

namespace Backend.Controllers;

[ApiController]
[Route("api/subjects")]
public class SubjectsController : ControllerBase
{
    private readonly ISubjectService _subjectService;
    private readonly ApplicationDbContext _context;
    private readonly ILogger<SubjectsController> _logger;
    private readonly IFastApiClient _fastApiClient;
    private readonly IConfiguration _configuration;
    private readonly IStorageService _storage;
    private readonly IContentAccessService _contentAccess;
    private readonly IDocumentWatermarkService _watermark;
    private readonly IWalletService _wallet;
    private readonly INtfyService _ntfy;
    private readonly ICatalogCommissionService _commission;

    private readonly ICatalogRemovalService _catalogRemoval;
    private readonly IPreviewPdfCache _previewCache;

    public SubjectsController(
        ISubjectService subjectService,
        ApplicationDbContext context,
        ILogger<SubjectsController> logger,
        IFastApiClient fastApiClient,
        IConfiguration configuration,
        IStorageService storage,
        IContentAccessService contentAccess,
        IDocumentWatermarkService watermark,
        IWalletService wallet,
        INtfyService ntfy,
        ICatalogCommissionService commission,
        ICatalogRemovalService catalogRemoval,
        IPreviewPdfCache previewCache)
    {
        _catalogRemoval = catalogRemoval;
        _previewCache = previewCache;
        _subjectService = subjectService;
        _context = context;
        _logger = logger;
        _fastApiClient = fastApiClient;
        _configuration = configuration;
        _storage = storage;
        _contentAccess = contentAccess;
        _watermark = watermark;
        _wallet = wallet;
        _ntfy = ntfy;
        _commission = commission;
    }

    private class PythonRecsResponse { public List<object>? Recommendations { get; set; } }

    /// <summary>
    /// Subject ne porte pas ExamType/Level/Year/Session/Durée/Difficulté :
    /// ces champs vivent sur l'Exam créé à l'upload et rattaché via
    /// Exam.SubjectId. Sans cet enrichissement, le catalogue retombait sur
    /// les valeurs par défaut du frontend ("BEPC", année courante...) au
    /// lieu des vraies informations saisies par l'admin. Quand plusieurs
    /// Exam partagent un même Subject (catégories historiques), on prend
    /// le plus récent.
    /// </summary>
    private async Task<Dictionary<int, Exam>> GetPrimaryExamsAsync(IEnumerable<int> subjectIds)
    {
        var ids = subjectIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<int, Exam>();

        var exams = await _context.Exams.AsNoTracking()
            .Where(e => e.SubjectId != null && ids.Contains(e.SubjectId.Value) && !e.IsDeleted)
            .ToListAsync();

        return exams
            .GroupBy(e => e.SubjectId!.Value)
            .Select(g => g.OrderByDescending(e => e.CreatedAt).First())
            .ToDictionary(e => e.SubjectId!.Value);
    }

    /// <summary>
    /// Matières qui portent une vidéo (contenus de la bibliothèque) : sert à donner le
    /// type réel d'un contenu sans épreuve (livre ou vidéo), voir <see cref="KindOf"/>.
    /// </summary>
    private async Task<HashSet<int>> GetVideoSubjectIdsAsync(IEnumerable<int> subjectIds)
    {
        var ids = subjectIds.Distinct().ToList();
        if (ids.Count == 0) return new HashSet<int>();
        return (await _context.CourseContents.AsNoTracking()
            .Where(cc => ids.Contains(cc.SubjectId) && cc.VideoUrl != null)
            .Select(cc => cc.SubjectId).Distinct().ToListAsync()).ToHashSet();
    }

    /// <summary>Type du contenu (11/12/2026) : épreuve s'il a un Exam, sinon vidéo, sinon livre.</summary>
    private static string KindOf(Exam? exam, bool hasVideo) => exam != null ? "epreuve" : hasVideo ? "video" : "livre";

    private static object ProjectSubject(Subject s, Exam? exam, bool isAuthorVerified = false, bool hasVideo = false) => new
    {
        id = s.Id,
        publicId = s.PublicId, // plan UUID, lot 1 : identifiant à utiliser dans les liens
        slug = s.Slug ?? Backend.Utils.Slugs.FromTitle(s.Title), // décoratif (adresse /subject/<slug>-<publicId>)
        title = s.Title,
        description = s.Description,
        category = s.Category,
        thumbnailUrl = s.ThumbnailUrl,
        price = s.Price,
        isPublished = s.IsPublished,
        enrollmentCount = s.EnrollmentCount,
        isFeatured = s.IsFeatured,
        averageRating = s.AverageRating,
        totalRatings = s.TotalRatings,
        downloadCount = exam?.DownloadCount ?? s.DownloadCount ?? 0,
        createdAt = s.CreatedAt,
        updatedAt = s.UpdatedAt,
        isDeleted = s.IsDeleted,
        // Module 2, US-CAT-01/US-CAT-02 : filtre "Auteur Vérifié" côté
        // professeur-acheteur, basé sur le badge "Vérifié Diplôme" (Module 1).
        authorUserId = s.AuthorUserId,
        isAuthorVerified = isAuthorVerified,
        // Nécessaire pour le "mode évaluation" (POST /quizzes/exam/{examId}) :
        // sans cet id, le frontend n'a aucun moyen de savoir quelle épreuve
        // précise évaluer derrière ce Subject.
        examId = exam?.Id,
        examType = exam?.ExamType,
        // Livre ou vidéo : pas d'épreuve, la classe vient de la matière (avant : null, et le
        // catalogue affichait « BEPC » sur tous les livres).
        contentKind = KindOf(exam, hasVideo),
        level = exam?.Level ?? s.Level,
        // Niveau(x) de classe ciblé(s) par LA MATIÈRE elle-même (Subject.Level,
        // taggée en admin), distinct de `level` ci-dessus qui vient de l'Exam
        // (ex: "Terminale C" pour cette épreuve précise). Sert au sélecteur
        // matière+difficulté de la génération de quiz/fiches IA.
        subjectLevel = s.Level,
        year = exam?.Year,
        session = exam?.Session,
        durationMinutes = exam?.DurationMinutes,
        difficulty = exam?.Difficulty,
        hasCorrection = !string.IsNullOrEmpty(exam?.CorrectionUrl),
        // Lot 10.7 : langue d'origine ("en" pour une épreuve GCE).
        language = exam?.Language ?? s.Language ?? "fr",
        country = s.Country,
    };

    /// <summary>
    /// Identité de l'appelant pour le filtrage des brouillons : null si
    /// anonyme. Les endpoints de catalogue sont volontairement ouverts (la
    /// vitrine publique doit rester consultable sans compte), on ne peut donc
    /// pas s'appuyer sur [Authorize] pour lire l'utilisateur.
    /// </summary>
    private (int? userId, bool isAdmin) CurrentViewer()
    {
        try
        {
            if (User?.Identity?.IsAuthenticated != true) return (null, false);
            return (User.GetUserId(), User.IsAdmin());
        }
        catch (UnauthorizedAccessException)
        {
            return (null, false);
        }
    }

    /// <summary>
    /// Un contenu non publié ne doit apparaître dans aucune liste publique
    /// (Module 17) : seul son auteur et un administrateur voient leurs
    /// brouillons. Sans ce filtre, protéger la publication ne sert à rien
    /// puisque les brouillons sont déjà exposés.
    /// </summary>
    private bool IsVisibleToViewer(Subject s, int? userId, bool isAdmin) =>
        s.IsPublished || isAdmin || (userId.HasValue && s.AuthorUserId == userId.Value);

    /// <summary>
    /// Même règle que <see cref="IsVisibleToViewer"/>, appliquée dans la
    /// requête SQL (passe de clôture du lot 0) : les listes publiques
    /// (populaires, vedettes, récents) filtraient après avoir pris les N
    /// premiers contenus, et renvoyaient donc moins d'éléments que demandé
    /// dès qu'un brouillon figurait parmi eux.
    /// </summary>
    private IQueryable<Subject> VisibleSubjectsQuery(int? userId, bool isAdmin) =>
        _context.Subjects
            .WhereNotDeleted()
            .AsNoTracking()
            .Where(s => s.IsPublished || isAdmin || (userId != null && s.AuthorUserId == userId));

    private static int ClampListLimit(int limit) => limit < 1 || limit > 100 ? 20 : limit;

    /// <summary>
    /// Valeurs françaises équivalentes à un filtre reçu en anglais ou en
    /// français (« Mathematics » retrouve « Mathématiques »), en minuscules.
    /// </summary>
    private async Task<IReadOnlyList<string>> FrenchEquivalentsAsync(string value)
    {
        var index = HttpContext?.RequestServices.GetService<IContentTranslationIndex>();
        if (index == null) return new[] { value.Trim().ToLowerInvariant() };
        return (await index.GetAsync()).FrenchEquivalents(value);
    }

    [HttpGet]
    [OutputCache(PolicyName = CachePolicies.LecturePublique)]
    [ProducesResponseType(typeof(PaginationResponse<Subject>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? q = null,
        [FromQuery] string? category = null,
        [FromQuery] string? difficulty = null,
        [FromQuery] bool verifiedAuthorOnly = false,
        [FromQuery] string? contentLanguage = null,
        [FromQuery] string? country = null,
        [FromQuery] string? level = null,
        [FromQuery] string? kind = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string sortBy = "createdAt",
        [FromQuery] string sortOrder = "desc")
    {
        try
        {
            if (page < 1) page = 1;
            pageSize = Math.Clamp(pageSize, 1, 500);

            var (viewerId, viewerIsAdmin) = CurrentViewer();
            var query = _context.Subjects
                .Where(s => !s.IsDeleted)
                // Module 17 : les brouillons ne sortent jamais du catalogue
                // public  seul leur auteur, ou un administrateur, les voit.
                .Where(s => s.IsPublished || viewerIsAdmin || (viewerId != null && s.AuthorUserId == viewerId))
                .AsQueryable();

            if (verifiedAuthorOnly)
                query = query.Where(s => s.AuthorUserId != null &&
                    _context.TutorProfiles.Any(tp => tp.UserId == s.AuthorUserId && tp.IsDiplomaVerified));

            if (!string.IsNullOrWhiteSpace(q))
            {
                // Recherche dans les deux langues (titre et description anglais).
                var lower = q.ToLower();
                query = query.Where(s =>
                    s.Title.ToLower().Contains(lower) ||
                    (s.Description != null && s.Description.ToLower().Contains(lower)) ||
                    (s.TitleEn != null && s.TitleEn.ToLower().Contains(lower)) ||
                    (s.DescriptionEn != null && s.DescriptionEn.ToLower().Contains(lower)));
            }

            if (!string.IsNullOrWhiteSpace(category))
            {
                var categories = await FrenchEquivalentsAsync(category);
                query = query.Where(s => s.Category != null && categories.Contains(s.Category.ToLower()));
            }

            // Niveau (27/11/2026) : le mobile l'envoyait déjà, il était ignoré. Correspondance partielle sans casse
            // (« Terminale » trouve « Terminale C »), sur le niveau de la matière ou de l'une de ses épreuves.
            if (!string.IsNullOrWhiteSpace(level))
            {
                var lvl = level.Trim().ToLower();
                query = query.Where(s =>
                    (s.Level != null && s.Level.ToLower().Contains(lvl)) ||
                    _context.Exams.Any(e => e.SubjectId == s.Id && !e.IsDeleted && e.Level != null && e.Level.ToLower().Contains(lvl)));
            }

            if (!string.IsNullOrWhiteSpace(difficulty))
            {
                var difficulties = await FrenchEquivalentsAsync(difficulty);
                query = query.Where(s => _context.Exams.Any(e =>
                    e.SubjectId == s.Id && !e.IsDeleted &&
                    e.Difficulty != null && difficulties.Contains(e.Difficulty.ToLower())));
            }

            // Lot 10.7 : langue d'origine de l'épreuve (« en » : GCE), null = français.
            var wantedLanguage = ContentSourceLanguage.Normalize(contentLanguage);
            if (wantedLanguage == ContentLanguage.English)
                query = query.Where(s => s.Language == ContentLanguage.English);
            else if (wantedLanguage == ContentLanguage.French)
                query = query.Where(s => s.Language == null || s.Language != ContentLanguage.English);

            // Lot 10.8 : pays du contenu (« CM », « GA »…), tous les pays si absent.
            if (!string.IsNullOrWhiteSpace(country))
            {
                var wantedCountry = country.Trim().ToUpperInvariant();
                query = query.Where(s => s.Country == wantedCountry);
            }

            // Type de contenu (11/12/2026) : « epreuve », « livre » ou « video » (même règle que KindOf).
            switch (kind?.Trim().ToLowerInvariant())
            {
                case "epreuve":
                    query = query.Where(s => _context.Exams.Any(e => e.SubjectId == s.Id && !e.IsDeleted));
                    break;
                case "video":
                    query = query.Where(s => !_context.Exams.Any(e => e.SubjectId == s.Id && !e.IsDeleted)
                        && _context.CourseContents.Any(c => c.SubjectId == s.Id && c.VideoUrl != null));
                    break;
                case "livre":
                    query = query.Where(s => !_context.Exams.Any(e => e.SubjectId == s.Id && !e.IsDeleted)
                        && !_context.CourseContents.Any(c => c.SubjectId == s.Id && c.VideoUrl != null)
                        && _context.CourseContents.Any(c => c.SubjectId == s.Id && c.DocumentUrl != null));
                    break;
            }

            var totalCount = await query.CountAsync();

            var isAscending = sortOrder.ToLower() != "desc";
            query = sortBy.ToLower() switch
            {
                "price" => isAscending ? query.OrderBy(s => s.Price) : query.OrderByDescending(s => s.Price),
                "title" => isAscending ? query.OrderBy(s => s.Title) : query.OrderByDescending(s => s.Title),
                // "Les épreuves les plus téléchargées" (landing page) : sans ce cas,
                // sortBy=popular retombait silencieusement sur createdAt desc et le
                // titre de la section ne correspondait à rien de réel.
                "popular" => isAscending ? query.OrderBy(s => s.DownloadCount) : query.OrderByDescending(s => s.DownloadCount),
                "recent" => query.OrderByDescending(s => s.CreatedAt),
                "featured" => query.OrderByDescending(s => s.IsFeatured).ThenByDescending(s => s.CreatedAt),
                _ => isAscending ? query.OrderBy(s => s.CreatedAt) : query.OrderByDescending(s => s.CreatedAt)
            };

            var subjects = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            var examMap = await GetPrimaryExamsAsync(subjects.Select(s => s.Id));
            var verifiedAuthorIds = await GetVerifiedAuthorIdsAsync(subjects.Select(s => s.AuthorUserId));
            var videoIds = await GetVideoSubjectIdsAsync(subjects.Select(s => s.Id));
            var projected = subjects.Select(s => ProjectSubject(s, examMap.GetValueOrDefault(s.Id),
                s.AuthorUserId.HasValue && verifiedAuthorIds.Contains(s.AuthorUserId.Value), videoIds.Contains(s.Id))).ToList();
            var response = new PaginationResponse<object>(projected, totalCount, page, pageSize);
            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la récupération des cours");
            return StatusCode(500, "Erreur serveur");
        }
    }

    private async Task<HashSet<int>> GetVerifiedAuthorIdsAsync(IEnumerable<int?> authorUserIds)
    {
        var ids = authorUserIds.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        if (ids.Count == 0) return new HashSet<int>();
        var verified = await _context.TutorProfiles
            .Where(tp => ids.Contains(tp.UserId) && tp.IsDiplomaVerified)
            .Select(tp => tp.UserId)
            .ToListAsync();
        return verified.ToHashSet();
    }

    /// <summary>
    /// Helper method to sort subjects
    /// </summary>
    private List<Subject> SortSubjects(IEnumerable<Subject> subjects, string sortBy, string sortOrder)
    {
        var isAscending = sortOrder?.ToLower() != "desc";
        
        var sorted = sortBy?.ToLower() switch
        {
            "price" => isAscending 
                ? subjects.OrderBy(s => s.Price).ToList()
                : subjects.OrderByDescending(s => s.Price).ToList(),
            "title" => isAscending
                ? subjects.OrderBy(s => s.Title).ToList()
                : subjects.OrderByDescending(s => s.Title).ToList(),
            "createdAt" => isAscending
                ? subjects.OrderBy(s => s.CreatedAt).ToList()
                : subjects.OrderByDescending(s => s.CreatedAt).ToList(),
            _ => subjects.OrderByDescending(s => s.CreatedAt).ToList() // Default sort
        };
        
        return sorted;
    }

    [HttpGet("{id:entityref}")]
    [OutputCache(PolicyName = CachePolicies.LecturePublique)]
    public async Task<IActionResult> GetById([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _context.Subjects.ResolveIdAsync(reference) is not { } id)
            return NotFound();
        try
        {
            var subject = await _subjectService.GetSubjectByIdAsync(id);
            if (subject == null)
                return NotFound();

            var (viewerId, viewerIsAdmin) = CurrentViewer();
            if (!IsVisibleToViewer(subject, viewerId, viewerIsAdmin))
                return NotFound();

            var examMap = await GetPrimaryExamsAsync(new[] { id });
            var isAuthorVerified = subject.AuthorUserId.HasValue &&
                await _context.TutorProfiles.AnyAsync(tp => tp.UserId == subject.AuthorUserId && tp.IsDiplomaVerified);

            // "X enseignants ont utilisé ce contenu dans leurs formations" (US-CAT-02) :
            // nombre de professeurs distincts (autres que l'auteur) l'ayant
            // ajouté à une leçon via "Ajouter à une formation".
            var usedByTeachersCount = await (
                from l in _context.CourseLessons
                join c in _context.Courses on l.CourseId equals c.Id
                where l.SourceSubjectId == id
                select c.InstructorId
            ).Distinct().CountAsync();

            var projected = System.Text.Json.Nodes.JsonNode.Parse(
                System.Text.Json.JsonSerializer.Serialize(ProjectSubject(subject, examMap.GetValueOrDefault(id), isAuthorVerified, (await GetVideoSubjectIdsAsync(new[] { id })).Contains(id))))!.AsObject();
            projected["usedByTeachersCount"] = usedByTeachersCount;

            // "Assigné par [Nom]" (US-CLA-04) : affiché uniquement si l'élève
            // connecté y accède via une assignation de classe (pas un achat).
            try
            {
                var userId = User.GetUserId();
                var assignerName = await (
                    from tcc in _context.TeacherClassContents
                    join cs in _context.TeacherClassStudents on tcc.TeacherClassId equals cs.TeacherClassId
                    join teacher in _context.Users on tcc.AssignedByUserId equals teacher.Id
                    where tcc.SubjectId == id && cs.StudentId == userId
                    select teacher.FirstName + " " + teacher.LastName
                ).FirstOrDefaultAsync();
                if (assignerName != null) projected["assignedByTeacherName"] = assignerName;
            }
            catch (UnauthorizedAccessException) { /* utilisateur anonyme : pas d'assignation à afficher */ }

            return Ok(projected);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la récupération du cours {SubjectId}", id);
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Création d'une matière  réservée au professeur et à l'administrateur
    /// (Module 17 : cet endpoint n'exigeait aucune authentification et liait
    /// directement l'entité au corps de la requête).
    /// </summary>
    [HttpPost]
    [Authorize(Policy = "InstructorOnly")]
    public async Task<IActionResult> Create([FromBody] SubjectCreateRequest request)
    {
        try
        {
            var userId = User.GetUserId();
            var isAdmin = User.IsAdmin();

            // Décision du 2026-10-26 : publier exige un e-mail vérifié.
            if (await VerifiedEmailRequirement.CheckAsync(_context, userId, isAdmin,
                    ContentLanguage.Parse(Request.Query[ContentLanguage.QueryParameter].FirstOrDefault()) == ContentLanguage.English) is { } unverified)
                return unverified;

            var subject = new Subject
            {
                Title = Backend.Utils.ContentTitles.Clean(request.Title),
                Description = request.Description,
                Category = request.Category,
                Level = request.Level,
                Language = ContentSourceLanguage.Normalize(request.Language),
                ThumbnailUrl = request.ThumbnailUrl,
                // Module 8 : le fichier est déposé AVANT cet appel, via un
                // endpoint d'upload dédié (voir AdminUploadsController /
                // TeacherContentUploadsController)  ce contrôleur ne reçoit
                // ici que son adresse, jamais le fichier lui-même.
                DocumentUrl = request.DocumentUrl,
                // FCFA : devise sans sous-unité, jamais de montant fractionnaire.
                Price = decimal.Round(request.Price, 0, MidpointRounding.AwayFromZero),
                // La publication reste une décision humaine passant par
                // l'endpoint d'approbation administrateur.
                IsPublished = false,
                // L'auteur détermine à qui revient le revenu de la vente : il
                // est déduit du jeton, jamais accepté depuis la requête. Le
                // contenu créé par un administrateur reste sans auteur, comme
                // le contenu historique, pour ne pas créditer un compte
                // d'administration des revenus d'une vente.
                AuthorUserId = isAdmin ? null : userId,
            };

            // Module 7 : le score WinAI et la part plateforme ne sont JAMAIS
            // acceptés depuis la requête (un professeur pourrait sinon
            // déclarer un score artificiellement bas pour réduire sa
            // commission)  ré-évalués ici, côté serveur, à partir du fichier
            // réellement déposé. Best-effort : une évaluation indisponible ne
            // bloque jamais la création, elle retombe sur la commission
            // plancher (10%), explicite et traçable via WinAiJustification.
            if (!string.IsNullOrWhiteSpace(subject.DocumentUrl))
            {
                await EvaluateAndStoreCommissionAsync(subject, request.Title);
            }

            var created = await _subjectService.CreateSubjectAsync(subject);

            // Épreuve ou corrigé publié par un professeur : on crée l'Exam rattaché, comme le fait
            // la mise en ligne admin. C'est lui qui fait d'un contenu une épreuve dans le catalogue
            // (contentKind) ; sans lui, l'épreuve passait pour un livre. Non publié tant que
            // l'administrateur n'a pas validé le contenu (ApproveSubject le publie).
            var kind = request.Type?.Trim().ToLowerInvariant();
            if (kind is "epreuve" or "correction")
            {
                _context.Exams.Add(new Exam
                {
                    Title = created.Title,
                    Description = created.Description,
                    ExamType = string.Empty,
                    Category = created.Category ?? string.Empty,
                    Year = int.TryParse(request.Year, out var y) && y is >= 1900 and <= 2100 ? y : 0,
                    Level = created.Level,
                    Difficulty = request.Difficulty,
                    DocumentUrl = kind == "epreuve" ? created.DocumentUrl : null,
                    CorrectionUrl = kind == "correction" ? created.DocumentUrl : null,
                    Language = created.Language,
                    SubjectId = created.Id,
                    IsPublished = false,
                    CreatedAt = DateTime.UtcNow,
                });
                await _context.SaveChangesAsync();
            }

            // Pont manquant trouvé en production : "Mes contenus" côté
            // professeur (TeacherContentController.GetMine/GetStats) lit
            // exclusivement CourseContents.CreatedByUserId, jamais Subjects.
            // Rien ne créait jamais cette ligne pour un dépôt via ce contrôleur
            // (upload admin/professeur, Module 8) : le contenu publié restait
            // invisible du professeur bien qu'enregistré. Un seul
            // CourseContent par Subject suffit ici (pas une leçon de
            // formation), avec le même statut de revue que Subject.IsPublished.
            if (created.AuthorUserId.HasValue)
            {
                _context.CourseContents.Add(new Models.Entities.CourseContent
                {
                    SubjectId = created.Id,
                    Title = created.Title,
                    Description = created.Description,
                    DocumentUrl = created.DocumentUrl,
                    CreatedByUserId = created.AuthorUserId,
                    Status = created.IsPublished ? "published" : "review",
                });
                await _context.SaveChangesAsync();
            }

            return CreatedAtAction(nameof(GetById), new { id = created.PublicId }, created);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la création du cours");
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Module 7 : appelle l'évaluation WinAI (Python, synchrone) et fige le
    /// score, sa justification et la part plateforme qui en découle sur le
    /// contenu. Échec/indisponibilité  valeur de repli explicite (commission
    /// plancher), jamais de blocage de la création (cas limite du Module 7).
    /// </summary>
    private async Task EvaluateAndStoreCommissionAsync(Subject subject, string title)
    {
        try
        {
            var result = await _fastApiClient.PostAsync<AnalyzeContentUploadResponse>(
                "/api/teacher/analyze-content-upload",
                new AnalyzeContentUploadRequest { FileUrl = _storage.PresignGetUrl(subject.DocumentUrl!, TimeSpan.FromMinutes(10)), Filename = title, ContentKind = "epreuve" });

            subject.WinAiScore = result?.WinAiScore;
            subject.WinAiJustification = result?.WinAiJustification
                ?? "Évaluation WinAI indisponible au moment de la publication : commission plancher appliquée par défaut.";
            subject.PlatformCommissionRate = await _commission.RateForScoreAsync(result?.WinAiScore);
            subject.WinAiScoreEvaluatedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Évaluation WinAI (Module 7) indisponible pour la création de contenu");
            subject.WinAiJustification = "Évaluation WinAI indisponible au moment de la publication : commission plancher appliquée par défaut.";
            subject.PlatformCommissionRate = await _commission.RateForScoreAsync(null);
            subject.WinAiScoreEvaluatedAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Module 8 : analyse synchrone d'un fichier déjà déposé pour préremplir
    /// le formulaire de publication (professeur comme administrateur, la
    /// politique InstructorOnly couvrant les deux rôles). Consultatif
    /// uniquement : aucune valeur renvoyée ici n'est jamais publiée ni
    /// enregistrée telle quelle, l'utilisateur garde la main sur chaque champ.
    /// </summary>
    [HttpPost("analyze")]
    [Authorize(Policy = "InstructorOnly")]
    public async Task<IActionResult> AnalyzeUpload([FromBody] AnalyzeContentUploadRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FileUrl))
            return BadRequest(new { error = "file_url requis" });

        request.FileUrl = _storage.PresignGetUrl(request.FileUrl, TimeSpan.FromMinutes(10));
        // Lot 9.7b (18.17) : préremplissage demandé par l'auteur = aide de
        // publication (ai.feature.teacher_assist), débitée sur son budget au
        // coût réel. Droit ou budget absent : formulaire vide, sans erreur.
        // L'évaluation de la commission à la création reste à la charge de la
        // plateforme (EvaluateAndStoreCommissionAsync).
        AnalyzeContentUploadResponse? result = null;
        var gate = HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IAiFeatureGate>();
        var ticket = await gate.BeginAsync(User.GetUserId(), Backend.Services.Entitlements.EntitlementCatalog.AiTeacherAssist);
        if (ticket.Allowed)
        {
            try
            {
                result = await _fastApiClient.PostAsync<AnalyzeContentUploadResponse>("/api/teacher/analyze-content-upload", request);
            }
            finally
            {
                await gate.CompleteAsync(ticket, served: result != null);
            }
        }
        // Module 7, §7B : « le professeur doit pouvoir comprendre, avant
        // publication, quelle part lui revient ». Le score vient de Python,
        // mais la traduction en part plateforme reste une responsabilité du
        // .NET (grille modifiable par un administrateur) : calculée ici pour
        // être affichable côté prefill, à TITRE INDICATIF  elle sera
        // recalculée et figée côté serveur à la création réelle du contenu
        // (EvaluateAndStoreCommissionAsync), jamais acceptée depuis le client.
        var previewRate = await _commission.RateForScoreAsync(result?.WinAiScore);

        if (result == null)
        {
            return Ok(new
            {
                suggested = new SuggestedContentFieldsDto(),
                winaiScore = (decimal?)null,
                winaiJustification = (string?)null,
                extractionWarning = "WinAI indisponible pour l'instant : remplis le formulaire manuellement.",
                platformCommissionRatePreview = previewRate,
            });
        }
        return Ok(new
        {
            result.Suggested,
            result.WinAiScore,
            result.WinAiJustification,
            result.ExtractionWarning,
            platformCommissionRatePreview = previewRate,
        });
    }

    /// <summary>
    /// Mise à jour d'une matière  réservée à l'auteur du contenu et à
    /// l'administrateur, sur une liste blanche de champs (Module 17).
    /// </summary>
    [HttpPut("{id:entityref}")]
    [Authorize(Policy = "InstructorOnly")]
    public async Task<IActionResult> Update([FromRoute(Name = "id")] string idRef, [FromBody] SubjectUpdateRequest request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _context.Subjects.ResolveIdAsync(reference) is not { } id)
            return NotFound();
        try
        {
            var existing = await _subjectService.GetSubjectByIdAsync(id);
            if (existing == null) return NotFound();

            if (!User.IsAdmin() && existing.AuthorUserId != User.GetUserId())
                return StatusCode(403, new { error = "Vous ne pouvez modifier que vos propres contenus." });

            if (!string.IsNullOrWhiteSpace(request.Title)) existing.Title = Backend.Utils.ContentTitles.Clean(request.Title);
            if (request.Price.HasValue)
                existing.Price = decimal.Round(request.Price.Value, 0, MidpointRounding.AwayFromZero);

            existing.Description = request.Description;
            existing.Category = request.Category;
            existing.Level = request.Level;
            existing.ThumbnailUrl = request.ThumbnailUrl;
            existing.UpdatedAt = DateTime.UtcNow;

            var updated = await _subjectService.UpdateSubjectAsync(existing);
            return Ok(updated);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la mise à jour du cours {SubjectId}", id);
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Suppression d'une matière  réservée à l'auteur du contenu et à
    /// l'administrateur (Module 17).
    /// </summary>
    [HttpDelete("{id:entityref}")]
    [Authorize(Policy = "InstructorOnly")]
    public async Task<IActionResult> Delete([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _context.Subjects.ResolveIdAsync(reference) is not { } id)
            return NotFound();
        try
        {
            var existing = await _subjectService.GetSubjectByIdAsync(id);
            if (existing == null) return NotFound();

            if (!User.IsAdmin() && existing.AuthorUserId != User.GetUserId())
                return StatusCode(403, new { error = "Vous ne pouvez supprimer que vos propres contenus." });

            // Module 21 (décision §4.F/§6.4) : la suppression coupe l'accès
            // pour tout le monde, y compris les acheteurs passés, mais plus
            // silencieusement : chaque acheteur est remboursé par crédit de
            // portefeuille et le revenu de l'auteur est contre-passé. Lot 9.7a :
            // logique partagée avec le Catalogue et la bibliothèque admin
            // (CatalogRemovalService), qui la contournaient.
            var removal = await _catalogRemoval.RemoveAsync(id);
            if (removal == null)
                return NotFound();
            return NoContent();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la suppression du cours {SubjectId}", id);
            return StatusCode(500, "Erreur serveur");
        }
    }

    [HttpGet("search")]
    public async Task<IActionResult> Search(
        [FromQuery] string? q, 
        [FromQuery] int? limit = 50, 
        [FromQuery] string? sort = null,
        [FromQuery] bool? isFree = null)
    {
        try
        {
            var results = await _subjectService.SearchSubjectsAsync(q ?? "");

            var (viewerId, viewerIsAdmin) = CurrentViewer();
            results = results.Where(s => IsVisibleToViewer(s, viewerId, viewerIsAdmin));
            
            // ✅ AJOUTÉ: Filtre par isFree (prix = 0)
            if (isFree.HasValue && isFree.Value)
            {
                results = results.Where(s => s.Price == 0 || s.Price == null);
            }
            
            // Apply sorting if specified
            if (!string.IsNullOrEmpty(sort))
            {
                results = sort.ToLower() switch
                {
                    "popular" => results.OrderByDescending(s => s.EnrollmentCount),
                    "newest" => results.OrderByDescending(s => s.CreatedAt),
                    "alphabetical" => results.OrderBy(s => s.Title),
                    "rating" => results.OrderByDescending(s => s.AverageRating),
                    _ => results
                };
            }
            
            // Apply limit
            if (limit.HasValue && limit.Value > 0)
            {
                results = results.Take(limit.Value);
            }
            
            return Ok(results);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la recherche de cours");
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Obtenir les cours populaires
    /// GET /api/subjects/popular
    /// </summary>
    [HttpGet("popular")]
    [OutputCache(PolicyName = CachePolicies.LecturePublique)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPopular([FromQuery] int limit = 10)
    {
        try
        {
            _logger.LogInformation("Récupération des {Limit} cours populaires", limit);
            
            var (viewerId, viewerIsAdmin) = CurrentViewer();
            limit = ClampListLimit(limit);
            var popular = await VisibleSubjectsQuery(viewerId, viewerIsAdmin)
                .OrderByDescending(s => s.EnrollmentCount)
                .Take(limit)
                .ToListAsync();

            // Enrichir avec viewCount calculé depuis LearningHistories, en une requête pour toute la liste.
            var popularIds = popular.Select(s => s.Id).ToList();
            var viewCounts = await LecturesGroupees.ConsultationsParEpreuve(_context, popularIds)
                .ToDictionaryAsync(c => c.Key, c => c.Value);
            var enrichedSubjects = new List<dynamic>();
            foreach (var subject in popular)
            {
                var viewCount = viewCounts.GetValueOrDefault(subject.Id);

                enrichedSubjects.Add(new
                {
                    id = subject.Id,
                    publicId = subject.PublicId,
                    title = subject.Title,
                    description = subject.Description,
                    category = subject.Category,
                    thumbnailUrl = subject.ThumbnailUrl,
                    price = subject.Price,
                    isPublished = subject.IsPublished,
                    enrollmentCount = subject.EnrollmentCount,
                    averageRating = subject.AverageRating,
                    totalRatings = subject.TotalRatings,
                    viewCount = viewCount,
                    downloadCount = subject.DownloadCount ?? 0,
                    isFeatured = subject.IsFeatured
                });
            }

            return Ok(enrichedSubjects);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la récupération des cours populaires");
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Obtenir les cours en vedette (featured)
    /// GET /api/subjects/featured
    /// </summary>
    [HttpGet("featured")]
    [ProducesResponseType(typeof(List<Subject>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFeatured([FromQuery] int limit = 10)
    {
        try
        {
            _logger.LogInformation("Récupération des {Limit} cours en vedette", limit);
            var (viewerId, viewerIsAdmin) = CurrentViewer();
            limit = ClampListLimit(limit);
            return Ok(await VisibleSubjectsQuery(viewerId, viewerIsAdmin)
                .Where(s => s.IsFeatured)
                .Include(s => s.Contents)
                .OrderByDescending(s => s.CreatedAt)
                .Take(limit)
                .ToListAsync());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la récupération des cours en vedette");
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Obtenir les cours récents
    /// GET /api/subjects/recent
    /// </summary>
    [HttpGet("recent")]
    [ProducesResponseType(typeof(List<Subject>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRecent([FromQuery] int limit = 10)
    {
        try
        {
            _logger.LogInformation("Récupération des {Limit} cours récents", limit);
            var (viewerId, viewerIsAdmin) = CurrentViewer();
            limit = ClampListLimit(limit);
            return Ok(await VisibleSubjectsQuery(viewerId, viewerIsAdmin)
                .Include(s => s.Contents)
                .OrderByDescending(s => s.CreatedAt)
                .Take(limit)
                .ToListAsync());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la récupération des cours récents");
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Obtenir les cours par catégorie
    /// GET /api/subjects/by-category/{categoryName}
    /// </summary>
    [HttpGet("by-category/{name}")]
    [ProducesResponseType(typeof(PaginationResponse<Subject>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByCategory(
        string name,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        try
        {
            _logger.LogInformation("Récupération des cours pour la catégorie {Category}", name);
            // Nom reçu en anglais : on cherche aussi les catégories françaises équivalentes.
            var wanted = await FrenchEquivalentsAsync(name);
            var dbCategories = await _context.Subjects.AsNoTracking()
                .Where(s => !s.IsDeleted && s.Category != null).Select(s => s.Category!).Distinct().ToListAsync();
            var names = dbCategories.Where(c => wanted.Contains(c.ToLower())).DefaultIfEmpty(name).ToList();
            var results = Enumerable.Empty<Subject>();
            foreach (var n in names) results = results.Concat(await _subjectService.GetSubjectsByCategoryAsync(n));
            results = results.DistinctBy(s => s.Id).ToList();

            var (viewerId, viewerIsAdmin) = CurrentViewer();
            results = results.Where(s => IsVisibleToViewer(s, viewerId, viewerIsAdmin));

            var paginated = results
                .OrderByDescending(s => s.CreatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToList();

            var response = new PaginationResponse<Subject>(paginated, results.Count(), page, pageSize);
            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la récupération des cours par catégorie");
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Cours ayant au moins une épreuve du type d'examen donné (BEPC, Probatoire,
    /// Baccalauréat...). Le Subject n'a pas lui-même de champ "type d'examen" :
    /// cette information vit sur les Exam liés (Exam.SubjectId). Avant cet
    /// endpoint, le catalogue combinait un filtre matière (sur Subject.Category)
    /// avec un filtre examen tiré de /api/exams/by-type/{type}  deux jeux de
    /// données disjoints, sans lien entre les Subject affichés et les Exam
    /// renvoyés, d'où des combinaisons de filtres qui ne retrouvaient jamais
    /// les épreuves pourtant bien liées en base (ex: Mathématiques + BEPC).
    /// GET /api/subjects/by-exam-type/{examType}
    /// </summary>
    [HttpGet("by-exam-type/{examType}")]
    [ProducesResponseType(typeof(PaginationResponse<Subject>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByExamType(
        string examType,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        try
        {
            if (page < 1) page = 1;
            pageSize = Math.Clamp(pageSize, 1, 500);

            var (viewerId, viewerIsAdmin) = CurrentViewer();
            // Les types saisis en base sont souvent l'intitulé complet
            // (« IUT/Concours d'entrée – … ») : on retient tous ceux du même
            // groupe que le type demandé (voir ExamTypeGroups), pas seulement
            // le libellé exact.
            var allTypes = await _context.Exams.AsNoTracking()
                .Where(e => !e.IsDeleted && e.ExamType != null)
                .Select(e => e.ExamType)
                .Distinct()
                .ToListAsync();
            var requestedTypes = await FrenchEquivalentsAsync(examType);
            var matchingTypes = allTypes.Where(t => requestedTypes.Any(r => ExamTypeGroups.Matches(t, r))).ToList();

            var query = _context.Subjects
                .Where(s => !s.IsDeleted && _context.Exams.Any(e =>
                    e.SubjectId == s.Id && !e.IsDeleted &&
                    matchingTypes.Contains(e.ExamType)))
                .Where(s => s.IsPublished || viewerIsAdmin || (viewerId != null && s.AuthorUserId == viewerId))
                .OrderByDescending(s => s.CreatedAt);

            var totalCount = await query.CountAsync();
            var subjects = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

            var subjectIds = subjects.Select(s => s.Id).ToList();
            var matchingExams = await _context.Exams.AsNoTracking()
                .Where(e => e.SubjectId != null && subjectIds.Contains(e.SubjectId.Value) && !e.IsDeleted
                            && matchingTypes.Contains(e.ExamType))
                .ToListAsync();
            var examMap = matchingExams
                .GroupBy(e => e.SubjectId!.Value)
                .Select(g => g.OrderByDescending(e => e.CreatedAt).First())
                .ToDictionary(e => e.SubjectId!.Value);
            var projected = subjects.Select(s => ProjectSubject(s, examMap.GetValueOrDefault(s.Id))).ToList();

            var response = new PaginationResponse<object>(projected, totalCount, page, pageSize);
            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la récupération des cours par type d'examen {ExamType}", examType);
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Récupère toutes les catégories disponibles
    /// </summary>
    [HttpGet("categories")]
    [OutputCache(PolicyName = CachePolicies.LecturePublique)]
    public async Task<IActionResult> GetCategories([FromQuery] string? level = null)
    {
        try
        {
            var categories = await _subjectService.GetCategoriesAsync(level);
            return Ok(categories);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la récupération des catégories");
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Récupère les filtres disponibles pour la recherche
    /// </summary>
    [HttpGet("filters")]
    public async Task<IActionResult> GetFilters()
    {
        try
        {
            var filters = await _subjectService.GetFiltersAsync();
            return Ok(filters);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la récupération des filtres");
            return StatusCode(500, "Erreur serveur");
        }
    }

    /// <summary>
    /// Document que la visionneuse peut afficher pour un sujet du catalogue
    /// (Module 44, décision §11.1) : l'énoncé d'une épreuve, son corrigé, ou
    /// le fichier d'un livre. Les leçons de formation (Course/CourseLesson,
    /// Module 6/27) ne passent jamais par ici.
    /// </summary>
    private enum ViewerDocumentKind { Document, Correction }

    /// <param name="PreviewPages">
    /// Lot 9.7b (catalog.preview_pages) : null = document complet ; sinon
    /// nombre maximal de pages d'aperçu que le serveur a le droit de servir.
    /// </param>
    private sealed record ViewerDocument(Subject Subject, Exam? Exam, string StorageUrl, ViewerDocumentKind Kind, int? PreviewPages = null);

    /// <summary>En-têtes de l'aperçu (lus par les visionneuses web et mobile).</summary>
    public const string PreviewPagesHeader = "X-WinPlus-Preview-Pages";
    public const string TotalPagesHeader = "X-WinPlus-Total-Pages";

    /// <summary>
    /// Accès d'un compte à un contenu payant du catalogue : complet (gratuit,
    /// acheté, abonnement, parent, licence, formation), aperçu (droit
    /// catalog.preview_pages, énoncé ou livre seulement), ou fermé.
    /// </summary>
    private async Task<(bool Full, int PreviewPages)> ResolveAccessAsync(int userId, Subject subject, ViewerDocumentKind kind, int? courseId)
    {
        if (subject.Price <= 0) return (true, 0);
        var viaCourse = courseId != null && await IsReadableThroughCourseAsync(userId, subject.Id, courseId.Value);
        if (viaCourse || await _contentAccess.HasPaidContentAccessAsync(userId, subject, User.IsAdmin()))
            return (true, 0);
        if (kind == ViewerDocumentKind.Correction) return (false, 0);
        var entitlements = HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IEntitlementService>();
        var ent = await entitlements.GetAsync(userId);
        var pages = ent.Int(Backend.Services.Entitlements.EntitlementCatalog.CatalogPreviewPages);
        return (false, (int)Math.Clamp(pages, 0, 1000));
    }

    /// <summary>
    /// Vérifie qu'un utilisateur a le droit de consulter un sujet (gratuit,
    /// abonné, acheté ou assigné via une classe  Module 17) et retrouve le
    /// fichier demandé. Seul point d'entrée de la visionneuse : aucune route
    /// ne renvoie plus l'adresse du fichier au client.
    ///
    /// Sources, dans l'ordre :
    ///   - énoncé : Exam.DocumentUrl de l'épreuve la plus récente, sinon le
    ///     CourseContent.DocumentUrl du sujet (livre du catalogue, créé par
    ///     AdminLibraryController) ;
    ///   - corrigé : Exam.CorrectionUrl de l'épreuve la plus récente qui en a un.
    /// </summary>
    private async Task<(ViewerDocument? doc, IActionResult? error)> ResolveViewerDocumentAsync(int id, ViewerDocumentKind kind, int? courseId = null)
    {
        var subject = await _subjectService.GetSubjectByIdAsync(id);
        if (subject == null)
            return (null, NotFound(new { error = "Document introuvable." }));
        int? preview = null;

        // Un brouillon n'est consultable que par son auteur ou un
        // administrateur, comme dans le catalogue (Module 17).
        var (viewerId, viewerIsAdmin) = CurrentViewer();
        if (!IsVisibleToViewer(subject, viewerId, viewerIsAdmin))
            return (null, NotFound(new { error = "Document introuvable." }));

        if (subject.Price > 0)
        {
            int userId;
            try { userId = User.GetUserId(); }
            catch (UnauthorizedAccessException)
            {
                return (null, StatusCode(401, new { error = "Veuillez vous connecter pour accéder à ce document." }));
            }

            // Lot 9.7b (F13, 18.21) : une épreuve ou un livre ajouté à une
            // formation se lit dans la visionneuse par les inscrits de cette
            // formation (et par son auteur), sans achat séparé et toujours
            // sans téléchargement : même filigrane, même absence d'adresse.
            // Lot 9.7b (catalog.preview_pages) : sans accès, l'énoncé ou le
            // livre reste lisible en aperçu ; seules ses N premières pages
            // sont servies (découpe côté serveur, voir ViewStream).
            var (full, previewPages) = await ResolveAccessAsync(userId, subject, kind, courseId);
            if (!full)
            {
                if (previewPages <= 0)
                    return (null, StatusCode(403, new
                    {
                        error = kind == ViewerDocumentKind.Correction
                            ? "Le corrigé se débloque avec l'achat de ce contenu ou un abonnement qui inclut le catalogue."
                            : "Veuillez acheter ce contenu pour pouvoir y accéder.",
                        code = "content_locked",
                    }));
                preview = previewPages;
            }
        }

        if (kind == ViewerDocumentKind.Correction)
        {
            var examWithCorrection = await _context.Exams
                .Where(e => e.SubjectId == id && !e.IsDeleted && e.CorrectionUrl != null && e.CorrectionUrl != "")
                .OrderByDescending(e => e.CreatedAt)
                .FirstOrDefaultAsync();

            if (examWithCorrection == null)
                return (null, NotFound(new { error = "Le corrigé n'est pas encore disponible pour cette épreuve." }));

            return (new ViewerDocument(subject, examWithCorrection, examWithCorrection.CorrectionUrl!, kind, preview), null);
        }

        var exam = await _context.Exams
            .Where(e => e.SubjectId == id && !e.IsDeleted && e.DocumentUrl != null && e.DocumentUrl != "")
            .OrderByDescending(e => e.CreatedAt)
            .FirstOrDefaultAsync();

        if (exam != null)
            return (new ViewerDocument(subject, exam, exam.DocumentUrl!, kind, preview), null);

        // Livre du catalogue : pas d'Exam, le fichier vit sur le CourseContent.
        var bookUrl = await _context.CourseContents.AsNoTracking()
            .Where(c => c.SubjectId == id && c.DocumentUrl != null && c.DocumentUrl != "")
            .OrderBy(c => c.OrderIndex).ThenBy(c => c.Id)
            .Select(c => c.DocumentUrl)
            .FirstOrDefaultAsync();

        if (!string.IsNullOrEmpty(bookUrl))
            return (new ViewerDocument(subject, null, bookUrl, kind, preview), null);

        return (null, NotFound(new { error = "Le fichier n'est pas encore disponible pour ce contenu." }));
    }

    /// <summary>
    /// Lot 9.7b (F13) : vrai si la formation <paramref name="courseId"/>
    /// contient une leçon publiée qui référence ce contenu du catalogue, et si
    /// l'utilisateur y est inscrit (inscription active) ou en est l'auteur.
    /// </summary>
    private async Task<bool> IsReadableThroughCourseAsync(int userId, int subjectId, int courseId)
    {
        var inCourse = await _context.CourseLessons.AsNoTracking()
            .AnyAsync(l => l.CourseId == courseId && l.SourceSubjectId == subjectId && l.IsPublished);
        if (!inCourse) return false;
        return await _context.CourseEnrollments.AsNoTracking()
                   .AnyAsync(e => e.UserId == userId && e.CourseId == courseId && e.IsActive)
               || await _context.Courses.AsNoTracking()
                   .AnyAsync(c => c.Id == courseId && c.InstructorId == userId);
    }

    /// <summary>
    /// Libellé du filigrane : identité du compte connecté, lue en base (jamais
    /// fournie par le client), plus la date de consultation. L'identifiant
    /// interne permet de retrouver le compte même si le nom a été recadré.
    /// </summary>
    private async Task<string> BuildWatermarkLabelAsync(int userId)
    {
        var user = await _context.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.FirstName, u.LastName, u.Email })
            .FirstOrDefaultAsync();

        var name = $"{user?.FirstName} {user?.LastName}".Trim();
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(name)) parts.Add(name);
        if (!string.IsNullOrWhiteSpace(user?.Email)) parts.Add(user!.Email);
        parts.Add($"#{userId}");
        parts.Add(DateTime.UtcNow.ToString("dd/MM/yyyy HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture));
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Lot 9.7b : ce que la visionneuse peut montrer à l'utilisateur connecté
    /// pour ce contenu, sans charger le document.
    /// GET /api/subjects/{id}/view-access?courseId=
    /// → { document: full|preview|locked, correction: full|locked, previewPages }
    /// « preview » : seules les previewPages premières pages sont servies par
    /// /view (droit catalog.preview_pages ; le nombre total de pages est
    /// renvoyé par /view dans l'en-tête X-WinPlus-Total-Pages).
    /// </summary>
    [HttpGet("{id:entityref}/view-access")]
    [Authorize]
    public async Task<IActionResult> ViewAccess([FromRoute(Name = "id")] string idRef, [FromQuery] int? courseId = null)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _context.Subjects.ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var subject = await _subjectService.GetSubjectByIdAsync(id);
        var (viewerId, viewerIsAdmin) = CurrentViewer();
        if (subject == null || !IsVisibleToViewer(subject, viewerId, viewerIsAdmin))
            return NotFound(new { error = "Document introuvable." });
        var userId = User.GetUserId();
        var (fullDoc, previewPages) = await ResolveAccessAsync(userId, subject, ViewerDocumentKind.Document, courseId);
        var (fullCorrection, _) = await ResolveAccessAsync(userId, subject, ViewerDocumentKind.Correction, courseId);
        return Ok(new
        {
            document = fullDoc ? "full" : previewPages > 0 ? "preview" : "locked",
            correction = fullCorrection ? "full" : "locked",
            previewPages = fullDoc ? 0 : previewPages,
            price = subject.Price,
        });
    }

    /// <summary>
    /// Sert le PDF d'une épreuve, de son corrigé ou d'un livre à la
    /// visionneuse intégrée (web : pdf.js, mobile : lecteur embarqué), avec un
    /// filigrane nominatif incrusté côté serveur sur chaque page (Module 44,
    /// décisions §11.3/§11.4). Aucune adresse de fichier n'est jamais exposée :
    /// le client reçoit les octets via une requête authentifiée, pas un lien
    /// enregistrable ou partageable. Ce n'est pas un verrou absolu (capture
    /// d'écran toujours possible) : le filigrane en trace alors l'origine.
    ///
    /// GET /api/subjects/{id}/view?kind=document|correction&amp;preview=true|false
    /// </summary>
    [HttpGet("{id:entityref}/view")]
    [Authorize]
    public async Task<IActionResult> ViewStream([FromRoute(Name = "id")] string idRef, [FromQuery] bool preview = false, [FromQuery] string? kind = null, [FromQuery] int? courseId = null)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _context.Subjects.ResolveIdAsync(reference) is not { } id)
            return NotFound();
        var docKind = string.Equals(kind, "correction", StringComparison.OrdinalIgnoreCase)
            ? ViewerDocumentKind.Correction
            : ViewerDocumentKind.Document;

        var (doc, error) = await ResolveViewerDocumentAsync(id, docKind, courseId);
        if (error != null) return error;

        var userId = User.GetUserId();

        byte[] stamped;
        int? servedPreviewPages = null;
        var totalPages = 0;
        try
        {
            var bucket = _storage.Bucket;
            var s3Key = ExtractS3Key(doc!.StorageUrl, bucket);

            using var s3 = _storage.CreateS3Client();

            // Le filigrane est obligatoire : si l'incrustation échoue, on
            // refuse la consultation plutôt que de servir le fichier d'origine.
            var label = await BuildWatermarkLabelAsync(userId);
            if (doc.PreviewPages is int allowed)
            {
                // Lot 9.7b (catalog.preview_pages) : aperçu découpé. Le PDF
                // renvoyé ne contient que les premières pages ; il reste
                // toujours au moins une page réservée à l'achat ou à
                // l'abonnement (un document d'une page n'a pas d'aperçu).
                // Le découpage (sans filigrane) est mis en cache par version
                // du fichier : seule une requête de métadonnées part vers S3
                // quand l'aperçu est déjà prêt. Le filigrane nominatif est
                // posé ensuite, pour l'utilisateur courant, à chaque appel.
                var meta = await s3.GetObjectMetadataAsync(bucket, s3Key, HttpContext.RequestAborted);
                var version = !string.IsNullOrWhiteSpace(meta.ETag)
                    ? meta.ETag.Trim('"')
                    : meta.LastModified.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var key = new PreviewPdfKey(id, docKind.ToString(), s3Key, $"{version}:{meta.ContentLength}", allowed);
                var cut = await _previewCache.GetOrCreateAsync(key, async ct =>
                {
                    using var obj = await s3.GetObjectAsync(bucket, s3Key, ct);
                    using var buffer = new MemoryStream();
                    await obj.ResponseStream.CopyToAsync(buffer, ct);
                    return buffer.ToArray();
                }, HttpContext.RequestAborted);
                totalPages = cut.TotalPages;
                stamped = await _watermark.StampAsync(new MemoryStream(cut.Bytes), label, HttpContext.RequestAborted);
                servedPreviewPages = cut.ServedPages;
            }
            else
            {
                using var obj = await s3.GetObjectAsync(bucket, s3Key, HttpContext.RequestAborted);
                stamped = await _watermark.StampAsync(obj.ResponseStream, label, HttpContext.RequestAborted);
            }
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (PdfPreviewUnavailableException)
        {
            return StatusCode(403, new { error = "Ce document est trop court pour un aperçu. Achetez-le ou abonnez-vous pour le lire.", code = "preview_unavailable" });
        }
        catch (Amazon.S3.AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // 19/12/2026 : fichier absent du stockage (envois de septembre perdus avec l'ancien bucket).
            // Avant : 500, et la visionneuse disait « vérifiez votre connexion », ce qui était faux.
            // Maintenant : 404 explicite, et l'équipe le voit dans le journal pour renvoyer le PDF ou masquer la fiche.
            _logger.LogWarning("Fichier absent du stockage : document {Kind} du sujet {SubjectId} ({Url})", docKind, id, doc?.StorageUrl);
            return NotFound(new { error = "Ce document n'est pas disponible pour le moment.", code = "file_missing" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la préparation du document {Kind} du sujet {SubjectId}", docKind, id);
            return StatusCode(500, new { error = "Impossible de charger le document pour le moment." });
        }

        // Une ligne par (utilisateur, épreuve), pas par consultation :
        // rouvrir la visionneuse plusieurs fois gonflait l'historique et
        // le compteur « Épreuves téléchargées » à l'infini. C'est aussi
        // l'hypothèse déjà faite ailleurs (GetExamsRecommended exclut les
        // épreuves « déjà téléchargées » par un simple test d'existence).
        //
        // preview=true : appel silencieux de génération de vignette
        // (RealPagePreview du catalogue charge les 2 premières pages de
        // chaque épreuve gratuite dès l'affichage de la carte, sans que
        // l'élève n'ait rien demandé)  ça ne doit jamais compter comme une
        // consultation ni apparaître dans l'historique. Le corrigé n'est
        // pas compté non plus : il accompagne une épreuve déjà comptée.
        if (!preview && servedPreviewPages == null && docKind == ViewerDocumentKind.Document)
        {
            try
            {
                var examId = doc!.Exam?.Id;
                var alreadyLogged = await _context.DownloadHistories
                    .AnyAsync(d => d.UserId == userId && d.SubjectId == id && d.ExamId == examId);
                if (!alreadyLogged)
                {
                    if (doc.Exam != null) doc.Exam.DownloadCount += 1;
                    _context.DownloadHistories.Add(new DownloadHistory
                    {
                        UserId = userId,
                        SubjectId = id,
                        ExamId = examId,
                        FileName = $"{doc.Subject.Title}.pdf",
                        CreatedAt = DateTime.UtcNow,
                    });
                    await _context.SaveChangesAsync();
                }
            }
            catch (Exception ex)
            {
                // L'historique est une statistique : son échec ne doit pas
                // priver l'utilisateur d'un document auquel il a droit.
                _logger.LogWarning(ex, "Historique de consultation non enregistré pour le sujet {SubjectId}", id);
            }
        }

        // Pas de Content-Disposition: attachment ni de nom de fichier : le
        // document reste « en ligne », destiné à la visionneuse. no-store :
        // aucune copie en cache HTTP (navigateur, proxy) au-delà de
        // l'affichage en cours.
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, private";
        Response.Headers["Pragma"] = "no-cache";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        if (servedPreviewPages is int served)
        {
            Response.Headers[PreviewPagesHeader] = served.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (totalPages > 0)
                Response.Headers[TotalPagesHeader] = totalPages.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return File(stamped, "application/pdf");
    }

    /// <summary>
    /// Ancienne route de téléchargement (URL S3 présignée de 15 min, avec
    /// repli sur l'URL brute du fichier). Retirée par la décision §11.4 :
    /// épreuves, corrigés et livres ne sont plus jamais téléchargeables, pour
    /// personne, y compris les abonnés. Conservée uniquement pour répondre
    /// explicitement aux anciennes versions des applications au lieu d'une
    /// 404/405 muette  elle ne renvoie jamais d'adresse de fichier.
    /// GET|POST /api/subjects/{id}/download → 410
    /// </summary>
    [AcceptVerbs("GET", "POST", Route = "{id}/download")]
    public IActionResult Download(int id) =>
        StatusCode(StatusCodes.Status410Gone, new
        {
            error = "Le téléchargement des épreuves, corrigés et livres n'est plus disponible. Ouvrez le document dans la visionneuse de l'application.",
            viewerAvailable = true,
        });

    private static string ExtractS3Key(string documentUrl, string bucket)
    {
        if (documentUrl.StartsWith("s3://"))
        {
            var uri = new Uri(documentUrl);
            return uri.AbsolutePath.TrimStart('/');
        }
        if (documentUrl.StartsWith("http"))
        {
            var uri = new Uri(documentUrl);
            return uri.AbsolutePath.TrimStart('/');
        }
        return documentUrl;
    }

    /// <summary>
    /// Récupère les cours similaires  proxy vers le service Python IA
    /// </summary>
    [HttpGet("{id:entityref}/similar")]
    [OutputCache(PolicyName = CachePolicies.LecturePublique)]
    public async Task<IActionResult> GetSimilar([FromRoute(Name = "id")] string idRef, [FromQuery] int limit = 5)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _context.Subjects.ResolveIdAsync(reference) is not { } id)
            return NotFound();
        try
        {
            var result = await _fastApiClient.GetAsync<PythonRecsResponse>($"/api/recommendations/{id}?limit={limit}");
            if (result?.Recommendations != null)
                return Ok(result.Recommendations);

            // Fallback: similarity par catégorie depuis la DB locale
            var similar = await _subjectService.GetSimilarSubjectsAsync(id, limit);
            return Ok(similar);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la récupération des cours similaires pour {SubjectId}", id);
            return StatusCode(500, "Erreur serveur");
        }
    }
}
