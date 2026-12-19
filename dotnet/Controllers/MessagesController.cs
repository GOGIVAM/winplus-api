using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;
using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Utils;
using Backend.Services.TempsReel;

namespace Backend.Controllers;

public record StartConversationRequest(int ParticipantId, string FirstMessage);
public record SendMessageRequest(string? Content, string? Type, string? FileUrl, string? FileName, int? ReplyToMessageId, DateTime? ScheduledSendAt);
public record ReactToMessageRequest(string Emoji);
public record QuickRepliesRequest(string MessageText);
public record GenerateReplyRequest(string MessageText, string? Context);
public record ParentReportRequest(string StudentName, string SummaryText);
public record SaveTemplateRequest(string Name, string Text);

/// <summary>
/// Messagerie directe entre utilisateurs.
/// Le concept de "conversation" est une paire (currentUserId, otherUserId).
/// L'identifiant de la conversation dans l'URL est l'ID de l'autre participant.
///
/// GET  /api/messages/conversations
/// POST /api/messages/conversations
/// GET  /api/messages/conversations/{participantId}/messages
/// POST /api/messages/conversations/{participantId}/messages
/// PUT  /api/messages/conversations/{participantId}/read
/// </summary>
[ApiController]
[Route("api/messages")]
[Authorize]
public class MessagesController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<MessagesController> _logger;
    private readonly IHttpClientFactory _http;
    private readonly IStorageService _storage;
    private readonly ITempsReel _tempsReel;

    private static readonly Dictionary<string, string[]> AllowedAttachmentExtensions = new()
    {
        ["image"] = new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp" },
        ["pdf"] = new[] { ".pdf" },
        ["voice"] = new[] { ".webm", ".m4a", ".mp3", ".ogg", ".wav" },
        ["video"] = new[] { ".mp4", ".webm", ".mov", ".m4v" },
    };
    // Les vidéos pèsent nettement plus lourd qu'une image/PDF/note vocale :
    // une limite unique à 20 Mo aurait rejeté presque tous les cas d'usage réels.
    private const long MaxAttachmentSize = 20 * 1024 * 1024; // 20 Mo
    private const long MaxVideoAttachmentSize = 80 * 1024 * 1024; // 80 Mo

    public MessagesController(ApplicationDbContext db, ILogger<MessagesController> logger, IHttpClientFactory http, IStorageService storage, ITempsReel tempsReel)
    {
        _tempsReel = tempsReel;
        _db = db;
        _logger = logger;
        _http = http;
        _storage = storage;
    }

    private sealed record MessageModerationResult(string? Verdict, double Confidence, string? Reason, string? Action);

    private async Task<bool> IsMessageBlockedAsync(string content, int authorId)
    {
        try
        {
            var token = HttpContext.Request.Headers.Authorization.FirstOrDefault();
            var client = _http.CreateClient("FastApiClient");
            if (!string.IsNullOrEmpty(token) && token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                client.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token["Bearer ".Length..]);

            var resp = await client.PostAsJsonAsync("/api/admin/moderate-message", new
            {
                content = content[..Math.Min(content.Length, 800)],
                author_id = authorId,
                confidence_threshold = 0.8,
            });

            if (!resp.IsSuccessStatusCode) return false;
            var result = await resp.Content.ReadFromJsonAsync<MessageModerationResult>();
            return result?.Action == "hold_for_review";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Message moderation check failed  message autorisé par défaut");
            return false;
        }
    }

    /// <summary>Nouvelles conversations ouvertes par l'annuaire en 24 h, sans réponse, au-delà desquelles on refuse.</summary>
    public const int MaxOpenDirectoryStartsPerDay = 20;

    /// <summary>
    /// Annuaire de la messagerie (07/12/2026) : qui peut écrire le premier à quelqu'un qui
    /// n'est pas un contact lié. On écrit librement à un professeur (« chercher un professeur
    /// dans tout le catalogue ») ; un élève écrit à un autre élève. Un adulte (professeur,
    /// parent, établissement) n'écrit jamais le premier à un élève qui ne lui est pas lié :
    /// protection des mineurs, règle de l'audit des accès du 28/11/2026.
    /// </summary>
    public static bool OpenDirectoryAllows(string? senderRole, string? recipientRole)
    {
        var from = (senderRole ?? "").ToLowerInvariant();
        var to = (recipientRole ?? "").ToLowerInvariant();
        if (from is "" or "admin" || to is "" or "admin") return false;
        if (to == "teacher") return from is "student" or "teacher" or "parent" or "institution";
        return from == "student" && to == "student";
    }

    /// <summary>
    /// Null si me peut écrire à other ; sinon la réponse de refus. Contacts liés d'abord
    /// (AreLinkedAsync), puis l'annuaire : premier message selon OpenDirectoryAllows, réponse
    /// libre une fois que l'autre a écrit. Plafond de nouvelles conversations sans réponse
    /// par jour contre les envois en masse.
    /// </summary>
    private async Task<IActionResult?> CanWriteAsync(int me, int other)
    {
        if (await AreLinkedAsync(me, other)) return null;

        var roles = await _db.Users.AsNoTracking()
            .Where(u => (u.Id == me || u.Id == other) && u.IsActive && !u.IsDeleted)
            .Select(u => new { u.Id, u.Role }).ToListAsync();
        var myRole = roles.FirstOrDefault(r => r.Id == me)?.Role;
        var otherRole = roles.FirstOrDefault(r => r.Id == other)?.Role;
        if (myRole == null || otherRole == null)
            return StatusCode(403, new { error = "Vous ne pouvez envoyer un message qu'à vos contacts liés." });

        // L'autre m'a écrit le premier par l'annuaire : je peux lui répondre.
        if (OpenDirectoryAllows(otherRole, myRole) &&
            await _db.DirectMessages.AnyAsync(m => m.FromUserId == other && m.ToUserId == me))
            return null;

        if (!OpenDirectoryAllows(myRole, otherRole))
            return StatusCode(403, new { error = "Vous ne pouvez envoyer un message qu'à vos contacts liés." });

        // Conversation déjà ouverte : pas de plafond.
        if (await _db.DirectMessages.AnyAsync(m => m.FromUserId == me && m.ToUserId == other)) return null;

        var since = DateTime.UtcNow.AddHours(-24);
        var recent = await _db.DirectMessages.AsNoTracking()
            .Where(m => m.FromUserId == me && m.CreatedAt >= since).Select(m => m.ToUserId).Distinct().ToListAsync();
        var answered = await _db.DirectMessages.AsNoTracking()
            .Where(m => m.ToUserId == me && recent.Contains(m.FromUserId)).Select(m => m.FromUserId).Distinct().ToListAsync();
        if (recent.Except(answered).Count() >= MaxOpenDirectoryStartsPerDay)
            return StatusCode(429, new { error = "Trop de nouvelles conversations aujourd'hui. Attendez qu'on vous réponde ou réessayez demain." });
        return null;
    }

    /// <summary>
    /// Annuaire de la messagerie (07/12/2026) : recherche par nom des personnes à qui je peux
    /// écrire le premier. Un élève trouve les professeurs et les autres élèves ; un adulte ne
    /// trouve que les professeurs (jamais un élève qui ne lui est pas lié : ceux-là sont dans
    /// ses contacts). 20 résultats au plus, 2 lettres minimum, comptes actifs seulement.
    /// </summary>
    [HttpGet("people")]
    public async Task<IActionResult> SearchPeople([FromQuery] string? q)
    {
        var me = User.GetUserId();
        var text = (q ?? "").Trim();
        if (text.Length < 2) return Ok(Array.Empty<object>());
        var myRole = (await _db.Users.Where(u => u.Id == me).Select(u => u.Role).FirstOrDefaultAsync() ?? "").ToLowerInvariant();
        var roles = myRole == "student" ? new[] { "teacher", "student" } : new[] { "teacher" };
        if (myRole is "" or "admin") roles = Array.Empty<string>();

        var words = text.ToLower().Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3).ToArray();
        var query = _db.Users.AsNoTracking()
            .Where(u => u.Id != me && u.IsActive && !u.IsDeleted && roles.Contains(u.Role));
        foreach (var w in words)
        {
            var pattern = $"%{w.Replace("%", "").Replace("_", "")}%";
            query = query.Where(u => EF.Functions.ILike((u.FirstName ?? "") + " " + (u.LastName ?? ""), pattern));
        }
        var people = await query
            .OrderBy(u => u.Role == "teacher" ? 0 : 1).ThenBy(u => u.FirstName).ThenBy(u => u.LastName)
            .Take(20)
            .Select(u => new
            {
                u.Id,
                u.FirstName,
                u.LastName,
                u.Role,
                u.AvatarUrl,
                // Élève : sa classe seulement (pas de ville ni de contact) ; professeur : ville.
                Level = u.Role == "student" ? u.Level : null,
                City = u.Role == "teacher" ? u.City : null,
                IsTutor = u.Role == "teacher" && _db.TutorProfiles.Any(p => p.UserId == u.Id && p.IsActive),
            })
            .ToListAsync();
        return Ok(people);
    }

    private async Task<bool> AreLinkedAsync(int userId1, int userId2)
    {
        // 0. Administrateur : un administrateur contacte n'importe quel compte
        // (bouton « Contacter » de la console, alerte d'abonnement échoué), et
        // le compte contacté peut lui répondre. userId1 est l'expéditeur : un
        // compte n'écrit à un administrateur que si celui-ci lui a écrit d'abord.
        if (await _db.Users.AnyAsync(u => u.Id == userId1 && u.Role.ToLower() == "admin" && u.IsActive && !u.IsDeleted))
            return true;
        if (await _db.Users.AnyAsync(u => u.Id == userId2 && u.Role.ToLower() == "admin" && !u.IsDeleted) &&
            await _db.DirectMessages.AnyAsync(m => m.FromUserId == userId2 && m.ToUserId == userId1))
            return true;

        // 1. Parent-élève (dans les deux sens)  seulement une fois le lien
        // accepté par l'élève, pas dès l'envoi de la demande par le parent.
        if (await _db.ParentStudentLinks.AnyAsync(l =>
            l.Status == "accepted" &&
            ((l.ParentId == userId1 && l.StudentId == userId2) ||
             (l.ParentId == userId2 && l.StudentId == userId1))))
            return true;

        // 2. Même classe via TeacherClassStudent (prof-élève)
        var u1ClassIds = await _db.TeacherClassStudents
            .Where(tcs => tcs.StudentId == userId1)
            .Select(tcs => tcs.TeacherClassId)
            .Union(_db.TeacherClasses.Where(tc => tc.TeacherId == userId1).Select(tc => tc.Id))
            .ToListAsync();

        var u2ClassIds = await _db.TeacherClassStudents
            .Where(tcs => tcs.StudentId == userId2)
            .Select(tcs => tcs.TeacherClassId)
            .Union(_db.TeacherClasses.Where(tc => tc.TeacherId == userId2).Select(tc => tc.Id))
            .ToListAsync();

        if (u1ClassIds.Intersect(u2ClassIds).Any()) return true;

        // 3. Liaison directe prof-élève acceptée
        if (await _db.TeacherStudentLinks.AnyAsync(l =>
            l.Status == "accepted" &&
            ((l.TeacherId == userId1 && l.StudentId == userId2) ||
             (l.TeacherId == userId2 && l.StudentId == userId1))))
            return true;

        // 4. Même groupe d'étude
        var u1Groups = await _db.StudyGroupMembers
            .Where(m => m.UserId == userId1).Select(m => m.StudyGroupId).ToListAsync();
        var u2Groups = await _db.StudyGroupMembers
            .Where(m => m.UserId == userId2).Select(m => m.StudyGroupId).ToListAsync();
        if (u1Groups.Intersect(u2Groups).Any()) return true;

        // 5. Établissement ↔ élève rattaché et confirmé. Audit des accès du
        // 28/11/2026 : InstitutionStudents.InstitutionId (clé de la table
        // Institutions) était comparé à un User.Id ; le compte dont le numéro
        // valait N joignait les élèves de l'établissement N, et les vrais
        // comptes établissement n'étaient pas liés à leurs élèves.
        if (await _db.InstitutionStudents.AnyAsync(s =>
            s.IsActive && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted &&
            ((s.StudentId == userId2 && _db.Users.Any(u => u.Id == userId1 && u.Role == "institution" && u.InstitutionId == s.InstitutionId)) ||
             (s.StudentId == userId1 && _db.Users.Any(u => u.Id == userId2 && u.Role == "institution" && u.InstitutionId == s.InstitutionId)))))
            return true;

        // 6. Professeur ↔ élève inscrit à une de ses formations (Module 9,
        // US-FOR-07 : la relance d'inactivité crée un DirectMessage  sans ce
        // lien, l'élève recevait le message mais ne pouvait pas y répondre).
        if (await _db.CourseEnrollments.AnyAsync(e => e.IsActive &&
            ((e.Course.InstructorId == userId1 && e.UserId == userId2) ||
             (e.Course.InstructorId == userId2 && e.UserId == userId1))))
            return true;

        // 7. Répétiteur actif ↔ n'importe quel élève (messagerie pré-réservation,
        // référentiel §I.C : "l'élève et le répétiteur échangent avant de
        // confirmer"  par définition, aucune relation n'existe encore à ce
        // stade. Un profil répétiteur actif est public et bookable par
        // n'importe qui : le rendre injoignable en message contredirait le
        // bouton "Message" affiché sur sa fiche publique.
        // Audit des accès du 28/11/2026 : la règle valait dans les deux sens,
        // et un profil répétiteur activé en libre-service ouvrait l'écriture à
        // tous les comptes (mineurs compris). userId1 est toujours
        // l'expéditeur : on écrit librement À un répétiteur actif ; le
        // répétiteur ne répond qu'à quelqu'un qui lui a écrit (règle 8 pour
        // les réservations).
        if (await _db.TutorProfiles.AnyAsync(p => p.IsActive && p.UserId == userId2))
            return true;
        if (await _db.TutorProfiles.AnyAsync(p => p.UserId == userId1) &&
            await _db.DirectMessages.AnyAsync(m => m.FromUserId == userId2 && m.ToUserId == userId1))
            return true;

        // 8. Élève ayant déjà réservé une séance avec ce répétiteur (couvre le
        // cas où le profil a depuis été désactivé/mis en vacances : la
        // conversation ouverte pendant la relation ne doit pas se refermer).
        if (await _db.TutorBookings.AnyAsync(b =>
            (b.TutorProfile!.UserId == userId1 && b.StudentUserId == userId2) ||
            (b.TutorProfile!.UserId == userId2 && b.StudentUserId == userId1)))
            return true;

        // 9. Parent ↔ tuteur de son enfant (suivi de l'enfant, 14/12/2026 : bouton « Message » de la
        // carte du tuteur). Vaut dans les deux sens tant que le tuteur a une séance ou un accompagnement
        // avec un enfant lié au parent, même si son profil a été désactivé depuis.
        var childrenOf1 = _db.ParentStudentLinks.Where(l => l.ParentId == userId1 && l.Status == "accepted").Select(l => l.StudentId);
        var childrenOf2 = _db.ParentStudentLinks.Where(l => l.ParentId == userId2 && l.Status == "accepted").Select(l => l.StudentId);
        if (await _db.TutorBookings.AnyAsync(b =>
                (b.TutorProfile!.UserId == userId2 && childrenOf1.Contains(b.StudentUserId)) ||
                (b.TutorProfile!.UserId == userId1 && childrenOf2.Contains(b.StudentUserId))) ||
            await _db.TutorEngagements.AnyAsync(e =>
                (e.TutorProfile!.UserId == userId2 && childrenOf1.Contains(e.StudentUserId)) ||
                (e.TutorProfile!.UserId == userId1 && childrenOf2.Contains(e.StudentUserId))))
            return true;

        return false;
    }

    /// <summary>Retourne la liste des contacts avec qui l'utilisateur peut échanger.</summary>
    [HttpGet("contacts")]
    public async Task<IActionResult> GetContacts()
    {
        try
        {
            var me = User.GetUserId();
            var contactIds = new HashSet<int>();

            // 1. Enfants (si parent) / parents (si élève)
            var childIds = await _db.ParentStudentLinks
                .Where(l => l.ParentId == me && l.Status == "accepted").Select(l => l.StudentId).ToListAsync();
            var parentIds = await _db.ParentStudentLinks
                .Where(l => l.StudentId == me && l.Status == "accepted").Select(l => l.ParentId).ToListAsync();
            contactIds.UnionWith(childIds);
            contactIds.UnionWith(parentIds);

            // 2. Même classe (prof ou élève)
            var myClassIds = await _db.TeacherClasses
                .Where(tc => tc.TeacherId == me).Select(tc => tc.Id).ToListAsync();
            var studentIdsInMyClasses = await _db.TeacherClassStudents
                .Where(tcs => myClassIds.Contains(tcs.TeacherClassId))
                .Select(tcs => tcs.StudentId).ToListAsync();
            contactIds.UnionWith(studentIdsInMyClasses);

            var classIdsAsStudent = await _db.TeacherClassStudents
                .Where(tcs => tcs.StudentId == me).Select(tcs => tcs.TeacherClassId).ToListAsync();
            var teacherIdsFromClasses = await _db.TeacherClasses
                .Where(tc => classIdsAsStudent.Contains(tc.Id)).Select(tc => tc.TeacherId).ToListAsync();
            contactIds.UnionWith(teacherIdsFromClasses);

            // 3. Liaisons directes prof-élève acceptées
            var directLinks = await _db.TeacherStudentLinks
                .Where(l => l.Status == "accepted" && (l.TeacherId == me || l.StudentId == me))
                .Select(l => l.TeacherId == me ? l.StudentId : l.TeacherId)
                .ToListAsync();
            contactIds.UnionWith(directLinks);

            // 4. Mêmes groupes d'étude
            var myGroupIds = await _db.StudyGroupMembers
                .Where(m => m.UserId == me).Select(m => m.StudyGroupId).ToListAsync();
            var groupMemberIds = await _db.StudyGroupMembers
                .Where(m => myGroupIds.Contains(m.StudyGroupId) && m.UserId != me)
                .Select(m => m.UserId).ToListAsync();
            contactIds.UnionWith(groupMemberIds);

            // 5. Établissement ↔ élèves rattachés et confirmés (audit des accès
            // du 28/11/2026 : l'identifiant d'établissement était confondu avec
            // un identifiant de compte, voir AreLinkedAsync).
            var myInstitutionId = await _db.Users.Where(u => u.Id == me && u.Role == "institution")
                .Select(u => u.InstitutionId).FirstOrDefaultAsync();
            if (myInstitutionId is int myInst)
            {
                var instStudents = await _db.InstitutionStudents
                    .Where(s => s.InstitutionId == myInst && s.IsActive && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted)
                    .Select(s => s.StudentId).ToListAsync();
                contactIds.UnionWith(instStudents);
            }
            var myInstitutions = await _db.InstitutionStudents
                .Where(s => s.StudentId == me && s.IsActive && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted)
                .Select(s => s.InstitutionId).ToListAsync();
            var instAccounts = await _db.Users
                .Where(u => u.Role == "institution" && u.InstitutionId != null && myInstitutions.Contains(u.InstitutionId.Value))
                .Select(u => u.Id).ToListAsync();
            contactIds.UnionWith(instAccounts);

            contactIds.Remove(me);

            // Symétrique (voir GetConversations) : présentation journal identique
            // des deux côtés du lien parent-enfant.
            var linkedFamilyIds = (await _db.ParentStudentLinks
                .AsNoTracking()
                .Where(l => l.Status == "accepted" &&
                    ((l.ParentId == me && contactIds.Contains(l.StudentId)) ||
                     (l.StudentId == me && contactIds.Contains(l.ParentId))))
                .Select(l => l.ParentId == me ? l.StudentId : l.ParentId)
                .ToListAsync())
                .ToHashSet();

            var contacts = await _db.Users
                .AsNoTracking()
                .Where(u => contactIds.Contains(u.Id))
                .Select(u => new
                {
                    u.Id,
                    u.FirstName,
                    u.LastName,
                    u.Role,
                    u.AvatarUrl,
                    IsVerified = u.Role == "institution" && u.IsEmailVerified,
                })
                .ToListAsync();

            var contactsWithDiscriminant = contacts.Select(c => new
            {
                c.Id,
                c.FirstName,
                c.LastName,
                c.Role,
                c.AvatarUrl,
                c.IsVerified,
                isLinkedChild = linkedFamilyIds.Contains(c.Id),
            });

            return Ok(contactsWithDiscriminant);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting contacts");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Liste toutes les conversations de l'utilisateur connecté.</summary>
    [HttpGet("conversations")]
    public async Task<IActionResult> GetConversations([FromQuery] bool archived = false)
    {
        try
        {
            var me = User.GetUserId();
            var now = DateTime.UtcNow;

            // Récupérer les IDs des participants avec qui on a échangé
            var fromIds = await _db.DirectMessages
                .AsNoTracking()
                .Where(m => m.ToUserId == me)
                .Select(m => m.FromUserId)
                .Distinct()
                .ToListAsync();

            var toIds = await _db.DirectMessages
                .AsNoTracking()
                .Where(m => m.FromUserId == me)
                .Select(m => m.ToUserId)
                .Distinct()
                .ToListAsync();

            var archivedIds = await _db.ArchivedConversations
                .AsNoTracking()
                .Where(a => a.UserId == me)
                .Select(a => a.OtherUserId)
                .ToListAsync();
            var archivedSet = archivedIds.ToHashSet();

            var participantIds = fromIds.Union(toIds).Distinct()
                .Where(pid => archived ? archivedSet.Contains(pid) : !archivedSet.Contains(pid))
                .ToList();

            var participants = await _db.Users
                .AsNoTracking()
                .Where(u => participantIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id);

            // Discriminant explicite "lien parent-enfant"  journal de bord plutôt
            // que chat (voir MessagesPage.tsx). Symétrique à dessein : que `me` soit
            // le parent ou l'enfant, la présentation calme doit être la même des
            // deux côtés (c'est un journal partagé, pas une vue parent uniquement) 
            // donc on vérifie les deux sens du lien, pas seulement "me est parent de".
            var linkedFamilyIds = (await _db.ParentStudentLinks
                .AsNoTracking()
                .Where(l => l.Status == "accepted" &&
                    ((l.ParentId == me && participantIds.Contains(l.StudentId)) ||
                     (l.StudentId == me && participantIds.Contains(l.ParentId))))
                .Select(l => l.ParentId == me ? l.StudentId : l.ParentId)
                .ToListAsync())
                .ToHashSet();

            // Dernier message et non-lus de toutes les conversations en deux requêtes (avant : deux par correspondant).
            var lastMessages = await LecturesGroupees.DernierMessageParCorrespondant(_db, me, participantIds, now)
                .ToDictionaryAsync(m => m.FromUserId == me ? m.ToUserId : m.FromUserId);
            var unreadCounts = await LecturesGroupees.NonLusParExpediteur(_db, me, participantIds)
                .ToDictionaryAsync(c => c.Key, c => c.Value);

            var conversations = new List<object>();
            foreach (var pid in participantIds)
            {
                var lastMsg = lastMessages.GetValueOrDefault(pid);
                var unread = unreadCounts.GetValueOrDefault(pid);

                if (!participants.TryGetValue(pid, out var p)) continue;

                conversations.Add(new
                {
                    id = pid,
                    participantName = $"{p.FirstName} {p.LastName}".Trim(),
                    participantRole = p.Role,
                    avatarUrl = p.AvatarUrl,
                    lastMessage = lastMsg?.Content ?? (lastMsg != null ? (lastMsg.Type == "text" ? null : "📎 Pièce jointe") : null),
                    lastMessageAt = lastMsg?.CreatedAt,
                    unreadCount = unread,
                    isLinkedChild = linkedFamilyIds.Contains(pid),
                });
            }

            conversations = conversations
                .OrderByDescending(c => (DateTime?)((dynamic)c).lastMessageAt ?? DateTime.MinValue)
                .Cast<object>()
                .ToList();

            return Ok(conversations);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting conversations");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Archive une conversation  pour soi uniquement, l'autre participant n'est pas affecté.</summary>
    [HttpPost("conversations/{participantId:entityref}/archive")]
    public async Task<IActionResult> ArchiveConversation([FromRoute(Name = "participantId")] string participantIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(participantIdRef) is not { } participantId) return NotFound();
        var me = User.GetUserId();
        // Archiver une conversation avec un utilisateur qui n'existe pas laissait une ligne orpheline (aucune clé étrangère ne la refuse).
        if (!await _db.Users.AnyAsync(u => u.Id == participantId))
            return NotFound(new { error = "Utilisateur introuvable." });
        var already = await _db.ArchivedConversations.AnyAsync(a => a.UserId == me && a.OtherUserId == participantId);
        if (!already)
        {
            _db.ArchivedConversations.Add(new ArchivedConversation { UserId = me, OtherUserId = participantId });
            await _db.SaveChangesAsync();
        }
        return Ok(new { success = true });
    }

    /// <summary>Désarchive une conversation.</summary>
    [HttpDelete("conversations/{participantId:entityref}/archive")]
    public async Task<IActionResult> UnarchiveConversation([FromRoute(Name = "participantId")] string participantIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(participantIdRef) is not { } participantId) return NotFound();
        var me = User.GetUserId();
        var entry = await _db.ArchivedConversations.FirstOrDefaultAsync(a => a.UserId == me && a.OtherUserId == participantId);
        if (entry != null)
        {
            _db.ArchivedConversations.Remove(entry);
            await _db.SaveChangesAsync();
        }
        return Ok(new { success = true });
    }

    /// <summary>Démarrer une nouvelle conversation (envoie le premier message).</summary>
    [HttpPost("conversations")]
    public async Task<IActionResult> StartConversation([FromBody] StartConversationRequest req)
    {
        try
        {
            var me = User.GetUserId();
            if (me == req.ParticipantId)
                return BadRequest(new { error = "Impossible de se contacter soi-même" });

            var other = await _db.Users.FindAsync(req.ParticipantId);
            if (other == null) return NotFound(new { error = "Utilisateur introuvable" });

            if (await CanWriteAsync(me, req.ParticipantId) is { } refusStart) return refusStart;

            if (ContentModeration.Check(req.FirstMessage) is { } refus) return ContentModeration.ToResult(refus);

            var msg = new DirectMessage
            {
                FromUserId = me,
                ToUserId = req.ParticipantId,
                Content = ContentSanitizer.CensorPhoneNumbers(req.FirstMessage),
            };
            _db.DirectMessages.Add(msg);
            await _db.SaveChangesAsync();

            return Ok(new { conversationId = req.ParticipantId, messageId = msg.Id, messagePublicId = msg.PublicId });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error starting conversation");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Upload d'une pièce jointe (image, PDF, note vocale, vidéo) pour la messagerie (US-MSG-02).</summary>
    [HttpPost("attachments")]
    [RequestSizeLimit(MaxVideoAttachmentSize)]
    public async Task<IActionResult> UploadAttachment([FromForm] IFormFile file, [FromForm] string type)
    {
        try
        {
            if (file == null || file.Length == 0)
                return BadRequest(new { error = "Aucun fichier fourni." });
            if (!AllowedAttachmentExtensions.TryGetValue(type, out var allowedExt))
                return BadRequest(new { error = "Type de pièce jointe invalide (image, pdf, voice ou video)." });

            var maxSize = type == "video" ? MaxVideoAttachmentSize : MaxAttachmentSize;
            if (file.Length > maxSize)
                return BadRequest(new { error = $"Fichier trop volumineux (max {maxSize / (1024 * 1024)} Mo)." });

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!allowedExt.Contains(ext))
                return BadRequest(new { error = $"Extension non autorisée pour ce type ({string.Join(", ", allowedExt)})." });

            var me = User.GetUserId();
            var key = $"chat-attachments/{me}/{Guid.NewGuid()}{ext}";
            using var stream = file.OpenReadStream();
            var url = await _storage.PutAsync(stream, key, file.ContentType);

            return Ok(new { url, fileName = file.FileName, type });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading message attachment");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Récupère les messages d'une conversation.</summary>
    [HttpGet("conversations/{participantId:entityref}/messages")]
    public async Task<IActionResult> GetMessages([FromRoute(Name = "participantId")] string participantIdRef,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 30)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(participantIdRef) is not { } participantId) return NotFound();
        try
        {
            var me = User.GetUserId();
            // Robustesse (03/12/2026) : plancher de pagination (page=-1 -> Skip négatif -> 500).
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 30;
            if (pageSize > 100) pageSize = 100;
            var now = DateTime.UtcNow;

            var page1 = await _db.DirectMessages
                .AsNoTracking()
                .Where(m => (m.FromUserId == me && m.ToUserId == participantId) ||
                            (m.FromUserId == participantId && m.ToUserId == me))
                // Un message programmé reste invisible du destinataire tant que l'heure n'est pas atteinte.
                .Where(m => m.ScheduledSendAt == null || m.ScheduledSendAt <= now || m.FromUserId == me)
                .OrderByDescending(m => m.CreatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            var ids = page1.Select(m => m.Id).ToList();
            var replyIds = page1.Where(m => m.ReplyToMessageId.HasValue).Select(m => m.ReplyToMessageId!.Value).Distinct().ToList();

            var reactions = await _db.DirectMessageReactions
                .AsNoTracking()
                .Where(r => ids.Contains(r.DirectMessageId))
                .ToListAsync();

            var replyPreviews = await _db.DirectMessages
                .AsNoTracking()
                .Where(m => replyIds.Contains(m.Id))
                .ToDictionaryAsync(m => m.Id);

            var messages = page1.Select(m => new
            {
                id = m.Id, publicId = m.PublicId,
                content = m.IsDeleted ? null : m.Content,
                type = m.Type,
                fileUrl = m.IsDeleted ? null : AttachmentLinks.ForReader(m.FileUrl, _storage, Request),
                fileName = m.FileName,
                isDeleted = m.IsDeleted,
                isFromMe = m.FromUserId == me,
                sentAt = m.CreatedAt,
                isRead = m.IsRead,
                readAt = m.ReadAt,
                scheduledSendAt = m.ScheduledSendAt,
                isPendingScheduled = m.ScheduledSendAt.HasValue && m.ScheduledSendAt > now,
                replyTo = m.ReplyToMessageId.HasValue && replyPreviews.TryGetValue(m.ReplyToMessageId.Value, out var rt)
                    ? new { id = rt.Id, publicId = rt.PublicId, content = rt.IsDeleted ? "Message supprimé" : (rt.Content ?? rt.FileName ?? "Pièce jointe"), isFromMe = rt.FromUserId == me }
                    : null,
                reactions = reactions.Where(r => r.DirectMessageId == m.Id)
                    .Select(r => new { userId = r.UserId, emoji = r.Emoji, isMine = r.UserId == me })
                    .ToList(),
            }).ToList();

            return Ok(messages.OrderBy(m => m.sentAt));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting messages");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Envoie un message dans une conversation.</summary>
    [HttpPost("conversations/{participantId:entityref}/messages")]
    public async Task<IActionResult> SendMessage([FromRoute(Name = "participantId")] string participantIdRef,
        [FromBody] SendMessageRequest req)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(participantIdRef) is not { } participantId) return NotFound();
        try
        {
            var me = User.GetUserId();
            var other = await _db.Users.FindAsync(participantId);
            if (other == null) return NotFound(new { error = "Utilisateur introuvable" });

            var type = string.IsNullOrWhiteSpace(req.Type) ? "text" : req.Type;
            if (string.IsNullOrWhiteSpace(req.Content) && string.IsNullOrWhiteSpace(req.FileUrl))
                return BadRequest(new { error = "Message vide : ajoute du texte ou une pièce jointe." });

            if (await CanWriteAsync(me, participantId) is { } refusSend) return refusSend;

            if (ContentModeration.Check(req.Content) is { } refus) return ContentModeration.ToResult(refus);

            if (!string.IsNullOrWhiteSpace(req.Content) && await IsMessageBlockedAsync(req.Content, me))
                return UnprocessableEntity(new { error = "Votre message contient un contenu inapproprié et n'a pas pu être envoyé." });

            if (req.ReplyToMessageId.HasValue)
            {
                var replyExists = await _db.DirectMessages.AnyAsync(m => m.Id == req.ReplyToMessageId.Value &&
                    ((m.FromUserId == me && m.ToUserId == participantId) || (m.FromUserId == participantId && m.ToUserId == me)));
                if (!replyExists) return BadRequest(new { error = "Message cité introuvable dans cette conversation." });
            }

            var isScheduled = req.ScheduledSendAt.HasValue && req.ScheduledSendAt.Value > DateTime.UtcNow;

            var msg = new DirectMessage
            {
                FromUserId = me,
                ToUserId = participantId,
                Content = ContentSanitizer.CensorPhoneNumbers(req.Content),
                Type = type,
                FileUrl = req.FileUrl,
                FileName = req.FileName,
                ReplyToMessageId = req.ReplyToMessageId,
                ScheduledSendAt = isScheduled ? req.ScheduledSendAt : null,
                ScheduledNotificationSent = !isScheduled,
            };
            _db.DirectMessages.Add(msg);
            await _db.SaveChangesAsync();

            // Temps réel : un message programmé n'est annoncé qu'à son heure (ScheduledMessageDeliveryService).
            if (!isScheduled) await _tempsReel.MessagePriveAsync(me, participantId, msg.Id);

            return Ok(new { id = msg.Id, publicId = msg.PublicId, sentAt = msg.CreatedAt, scheduledSendAt = msg.ScheduledSendAt });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending message");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Annule un message programmé avant son heure d'envoi (US-MSG-06).</summary>
    [HttpDelete("{id:entityref}/scheduled")]
    public async Task<IActionResult> CancelScheduled([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.DirectMessages) is not { } id) return NotFound();
        try
        {
            var me = User.GetUserId();
            var msg = await _db.DirectMessages.FirstOrDefaultAsync(m => m.Id == id);
            if (msg == null) return NotFound(new { error = "Message introuvable." });
            if (msg.FromUserId != me) return StatusCode(403, new { error = "Tu ne peux annuler que tes propres messages programmés." });
            if (!msg.ScheduledSendAt.HasValue || msg.ScheduledSendAt.Value <= DateTime.UtcNow)
                return BadRequest(new { error = "Ce message n'est plus programmé  il a déjà été envoyé." });

            _db.DirectMessages.Remove(msg);
            await _db.SaveChangesAsync();
            return Ok(new { success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error cancelling scheduled message");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Liste mes messages programmés pas encore envoyés (section "À envoyer", US-MSG-06).</summary>
    [HttpGet("scheduled")]
    public async Task<IActionResult> GetScheduled()
    {
        var me = User.GetUserId();
        var now = DateTime.UtcNow;
        var scheduled = await _db.DirectMessages
            .AsNoTracking()
            .Include(m => m.To)
            .Where(m => m.FromUserId == me && m.ScheduledSendAt != null && m.ScheduledSendAt > now)
            .OrderBy(m => m.ScheduledSendAt)
            .Select(m => new
            {
                id = m.Id, publicId = m.PublicId,
                participantId = m.ToUserId,
                participantName = m.To != null ? $"{m.To.FirstName} {m.To.LastName}".Trim() : null,
                content = m.Content,
                type = m.Type,
                scheduledSendAt = m.ScheduledSendAt,
            })
            .ToListAsync();
        return Ok(scheduled);
    }

    /// <summary>
    /// Recherche textuelle dans toutes mes conversations, avec filtres (US-MSG-09).
    /// Retourne le message trouvé et l'identité de la conversation ; le contexte
    /// (5 messages avant/après) est affiché en ouvrant la conversation ciblée
    /// côté front plutôt que renvoyé ici  évite un aller-retour N+1 par résultat.
    /// </summary>
    [HttpGet("search")]
    public async Task<IActionResult> Search(
        [FromQuery] string? q, [FromQuery] bool unreadOnly = false, [FromQuery] bool hasAttachment = false,
        [FromQuery] int? conversationId = null, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null)
    {
        var me = User.GetUserId();
        var now = DateTime.UtcNow;

        var query = _db.DirectMessages.AsNoTracking()
            .Where(m => (m.FromUserId == me || m.ToUserId == me) && !m.IsDeleted)
            .Where(m => m.ScheduledSendAt == null || m.ScheduledSendAt <= now || m.FromUserId == me);

        if (!string.IsNullOrWhiteSpace(q))
            query = query.Where(m => m.Content != null && EF.Functions.ILike(m.Content, $"%{q}%"));
        if (unreadOnly)
            query = query.Where(m => m.ToUserId == me && !m.IsRead);
        if (hasAttachment)
            query = query.Where(m => m.Type != "text");
        if (conversationId.HasValue)
            query = query.Where(m => m.FromUserId == conversationId.Value || m.ToUserId == conversationId.Value);
        if (from.HasValue)
            query = query.Where(m => m.CreatedAt >= from.Value);
        if (to.HasValue)
            query = query.Where(m => m.CreatedAt <= to.Value);

        var matches = await query.OrderByDescending(m => m.CreatedAt).Take(50).ToListAsync();

        var participantIds = matches.Select(m => m.FromUserId == me ? m.ToUserId : m.FromUserId).Distinct().ToList();
        var participants = await _db.Users.AsNoTracking()
            .Where(u => participantIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim());

        var results = matches.Select(m =>
        {
            var otherId = m.FromUserId == me ? m.ToUserId : m.FromUserId;
            return new
            {
                messageId = m.Id, messagePublicId = m.PublicId,
                conversationId = otherId,
                participantName = participants.GetValueOrDefault(otherId, "Utilisateur"),
                content = m.Content,
                type = m.Type,
                fileName = m.FileName,
                fileUrl = AttachmentLinks.ForReader(m.FileUrl, _storage, Request),
                sentAt = m.CreatedAt,
                isFromMe = m.FromUserId == me,
            };
        });

        return Ok(results);
    }

    /// <summary>Supprime (soft-delete) un de mes messages.</summary>
    [HttpDelete("{id:entityref}")]
    public async Task<IActionResult> DeleteMessage([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.DirectMessages) is not { } id) return NotFound();
        try
        {
            var me = User.GetUserId();
            var msg = await _db.DirectMessages.FirstOrDefaultAsync(m => m.Id == id);
            if (msg == null) return NotFound(new { error = "Message introuvable." });
            if (msg.FromUserId != me) return StatusCode(403, new { error = "Tu ne peux supprimer que tes propres messages." });

            msg.IsDeleted = true;
            await _db.SaveChangesAsync();
            await _tempsReel.ConversationModifieeAsync(msg.FromUserId, msg.ToUserId, msg.Id, "supprime");
            return Ok(new { success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting message");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Ajoute ou retire (toggle) ma réaction emoji sur un message.</summary>
    [HttpPost("{id:entityref}/react")]
    public async Task<IActionResult> React([FromRoute(Name = "id")] string idRef, [FromBody] ReactToMessageRequest req)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.DirectMessages) is not { } id) return NotFound();
        try
        {
            var me = User.GetUserId();
            var msg = await _db.DirectMessages.FirstOrDefaultAsync(m => m.Id == id);
            if (msg == null) return NotFound(new { error = "Message introuvable." });
            if (msg.FromUserId != me && msg.ToUserId != me)
                return StatusCode(403, new { error = "Tu n'as pas accès à ce message." });

            var existing = await _db.DirectMessageReactions
                .FirstOrDefaultAsync(r => r.DirectMessageId == id && r.UserId == me);

            if (existing != null && existing.Emoji == req.Emoji)
            {
                _db.DirectMessageReactions.Remove(existing);
            }
            else if (existing != null)
            {
                existing.Emoji = req.Emoji;
            }
            else
            {
                _db.DirectMessageReactions.Add(new DirectMessageReaction { DirectMessageId = id, UserId = me, Emoji = req.Emoji });
            }
            await _db.SaveChangesAsync();

            var current = await _db.DirectMessageReactions
                .Where(r => r.DirectMessageId == id)
                .Select(r => new { userId = r.UserId, emoji = r.Emoji, isMine = r.UserId == me })
                .ToListAsync();
            await _tempsReel.ConversationModifieeAsync(msg.FromUserId, msg.ToUserId, msg.Id, "reaction");
            return Ok(current);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reacting to message");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    private async Task<IActionResult> ProxyToPythonAsync(string path, object payload, bool debited = false)
    {
        var client = _http.CreateClient("FastApiClient");
        var token = HttpContext.Request.Headers.Authorization.FirstOrDefault();
        if (!string.IsNullOrEmpty(token) && token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token["Bearer ".Length..]);

        if (debited)
        {
            // Lot 9.7b (18.17) : rédaction demandée par l'utilisateur, incluse
            // dans tous les plans et débitée sur son budget WinAI. Les réponses
            // rapides proposées automatiquement à l'ouverture d'un message
            // restent absorbées par la plateforme (affichage automatique).
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
            return await Backend.Services.Entitlements.AiGateProxy.ProxyAsync(this, HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IAiFeatureGate>(),
                User.GetUserId(), null, "messaging", client, request, HttpContext.RequestAborted, copyStatus: true);
        }

        var res = await client.PostAsJsonAsync(path, payload);
        var body = await res.Content.ReadAsStringAsync();
        Response.StatusCode = (int)res.StatusCode;
        return Content(body, "application/json");
    }

    /// <summary>WinAI propose 3 réponses courtes contextuelles à un message reçu (US-MSG-07).</summary>
    [HttpPost("quick-replies")]
    public Task<IActionResult> QuickReplies([FromBody] QuickRepliesRequest req)
        => ProxyToPythonAsync("/api/messaging/quick-replies", new { message_text = req.MessageText });

    /// <summary>WinAI génère une réponse longue et rédigée pour un message complexe (US-MSG-07).</summary>
    [HttpPost("generate-reply")]
    public Task<IActionResult> GenerateReply([FromBody] GenerateReplyRequest req)
        => ProxyToPythonAsync("/api/messaging/generate-reply", new { message_text = req.MessageText, context = req.Context }, debited: true);

    /// <summary>WinAI formalise un résumé libre en communication destinée aux parents (US-MSG-10).</summary>
    [HttpPost("parent-report")]
    public Task<IActionResult> ParentReport([FromBody] ParentReportRequest req)
        => ProxyToPythonAsync("/api/messaging/parent-report", new { student_name = req.StudentName, summary_text = req.SummaryText }, debited: true);

    /// <summary>Mes modèles de message enregistrés (US-MSG-08).</summary>
    [HttpGet("templates")]
    public async Task<IActionResult> GetTemplates()
    {
        var me = User.GetUserId();
        var templates = await _db.MessageTemplates.AsNoTracking()
            .Where(t => t.UserId == me).OrderByDescending(t => t.CreatedAt).ToListAsync();
        return Ok(templates);
    }

    /// <summary>Enregistre un nouveau modèle (max 20 par utilisateur).</summary>
    [HttpPost("templates")]
    public async Task<IActionResult> CreateTemplate([FromBody] SaveTemplateRequest req)
    {
        var me = User.GetUserId();
        var count = await _db.MessageTemplates.CountAsync(t => t.UserId == me);
        if (count >= 20)
            return BadRequest(new { error = "Limite de 20 modèles atteinte. Supprime-en un pour en ajouter un nouveau." });
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Text))
            return BadRequest(new { error = "Nom et texte requis." });
        if (ContentModeration.Check(req.Name, req.Text) is { } refus) return ContentModeration.ToResult(refus);

        var template = new MessageTemplate { UserId = me, Name = req.Name.Trim(), Text = req.Text.Trim() };
        _db.MessageTemplates.Add(template);
        await _db.SaveChangesAsync();
        return Ok(template);
    }

    /// <summary>Modifie un modèle existant.</summary>
    [HttpPut("templates/{id:entityref}")]
    public async Task<IActionResult> UpdateTemplate([FromRoute(Name = "id")] string idRef, [FromBody] SaveTemplateRequest req)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.MessageTemplates) is not { } id) return NotFound();
        var me = User.GetUserId();
        var template = await _db.MessageTemplates.FirstOrDefaultAsync(t => t.Id == id && t.UserId == me);
        if (template == null) return NotFound();
        if (ContentModeration.Check(req.Name, req.Text) is { } refus) return ContentModeration.ToResult(refus);
        template.Name = req.Name.Trim();
        template.Text = req.Text.Trim();
        await _db.SaveChangesAsync();
        return Ok(template);
    }

    /// <summary>Supprime un modèle.</summary>
    [HttpDelete("templates/{id:entityref}")]
    public async Task<IActionResult> DeleteTemplate([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.MessageTemplates) is not { } id) return NotFound();
        var me = User.GetUserId();
        var template = await _db.MessageTemplates.FirstOrDefaultAsync(t => t.Id == id && t.UserId == me);
        if (template == null) return NotFound();
        _db.MessageTemplates.Remove(template);
        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    /// <summary>Marque tous les messages de la conversation comme lus.</summary>
    [HttpPut("conversations/{participantId:entityref}/read")]
    public async Task<IActionResult> MarkRead([FromRoute(Name = "participantId")] string participantIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(participantIdRef) is not { } participantId) return NotFound();
        try
        {
            var me = User.GetUserId();
            var unread = await _db.DirectMessages
                .Where(m => m.FromUserId == participantId && m.ToUserId == me && !m.IsRead)
                .ToListAsync();

            foreach (var m in unread)
            {
                m.IsRead = true;
                m.ReadAt = DateTime.UtcNow;
            }
            await _db.SaveChangesAsync();
            if (unread.Count > 0) await _tempsReel.MessagesLusAsync(me, participantId);

            return Ok(new { markedRead = unread.Count });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking messages as read");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }
}
