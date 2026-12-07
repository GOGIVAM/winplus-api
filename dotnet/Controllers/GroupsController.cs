using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Services;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Utils;

namespace Backend.Controllers;

public record CreateChatGroupRequest(string Name, string? PhotoUrl, List<int>? MemberIds, int? FromClassId);
public record SendGroupMessageRequest(string? Content, string? Type, string? FileUrl, string? FileName);
public record SetAnnouncementModeRequest(bool Enabled);

/// <summary>
/// Groupes de messagerie (US-MSG-03, Module 7) : classes, groupes de révision,
/// collègues. Distinct de MessagesController (1-1) et de CourseChannelController
/// (canal public par formation).
/// </summary>
[ApiController]
[Route("api/groups")]
[Authorize]
public class GroupsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<GroupsController> _logger;

    private readonly Backend.Services.TempsReel.ITempsReel _tempsReel;

    public GroupsController(ApplicationDbContext db, ILogger<GroupsController> logger, Backend.Services.TempsReel.ITempsReel tempsReel)
    {
        _tempsReel = tempsReel;
        _db = db;
        _logger = logger;
    }

    private async Task<bool> IsMemberAsync(int groupId, int userId) =>
        await _db.ChatGroupMembers.AnyAsync(m => m.ChatGroupId == groupId && m.UserId == userId);

    private async Task<bool> IsAdminAsync(int groupId, int userId) =>
        await _db.ChatGroupMembers.AnyAsync(m => m.ChatGroupId == groupId && m.UserId == userId && m.Role == "admin");

    /// <summary>Crée un groupe manuellement ou depuis une classe existante (import automatique des membres).</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateChatGroupRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { error = "Le nom du groupe est requis." });

        var me = User.GetUserId();
        // Audit des accès du 28/11/2026 : n'importe quelle classe de la
        // plateforme était importée (liste nominative et contact des élèves).
        if (req.FromClassId.HasValue &&
            !await _db.TeacherClasses.AnyAsync(c => c.Id == req.FromClassId.Value && c.TeacherId == me))
            return StatusCode(403, new { error = "Classe non autorisée.", message = "Classe non autorisée." });
        var group = new ChatGroup { Name = req.Name.Trim(), PhotoUrl = req.PhotoUrl, CreatorId = me };
        _db.ChatGroups.Add(group);
        await _db.SaveChangesAsync();

        var memberIds = new HashSet<int>(req.MemberIds ?? new List<int>());
        if (req.FromClassId.HasValue)
        {
            var classMembers = await _db.TeacherClassStudents
                .Where(tcs => tcs.TeacherClassId == req.FromClassId.Value)
                .Select(tcs => tcs.StudentId)
                .ToListAsync();
            memberIds.UnionWith(classMembers);
        }
        memberIds.Remove(me);
        // Seulement des comptes existants : un identifiant inconnu faisait
        // échouer tout l'enregistrement (clé étrangère) après création du groupe.
        var requested = memberIds.ToList();
        var existingIds = await _db.Users.AsNoTracking()
            .Where(u => requested.Contains(u.Id) && !u.IsDeleted)
            .Select(u => u.Id)
            .ToListAsync();
        // Audit des accès du 30/11 (décision de Georges) : seules les personnes déjà en relation avec le
        // créateur sont ajoutées ; les autres sont ignorées et comptées dans la réponse.
        var linked = await Backend.Services.GroupMemberRelations.LinkedAmongAsync(_db, me, existingIds);
        var validIds = existingIds.Where(linked.Contains).ToList();

        _db.ChatGroupMembers.Add(new ChatGroupMember { ChatGroupId = group.Id, UserId = me, Role = "admin" });
        foreach (var uid in validIds)
            _db.ChatGroupMembers.Add(new ChatGroupMember { ChatGroupId = group.Id, UserId = uid, Role = "member" });
        await _db.SaveChangesAsync();

        return Ok(new { id = group.Id, publicId = group.PublicId, name = group.Name, memberCount = validIds.Count + 1, notLinked = requested.Count - validIds.Count });
    }

    /// <summary>
    /// Retrouve une personne à ajouter à un groupe par son adresse e-mail, son
    /// identifiant (nom d'utilisateur, avec ou sans « @ ») ou son numéro
    /// d'utilisateur (avec ou sans « # »). Correspondance exacte uniquement :
    /// on ne peut pas parcourir les comptes ni deviner des e-mails par morceaux.
    /// </summary>
    [HttpGet("find-user")]
    public async Task<IActionResult> FindUser([FromQuery] string? q)
    {
        var me = User.GetUserId();
        var term = (q ?? string.Empty).Trim().TrimStart('@', '#').ToLower();
        if (term.Length == 0) return Ok(Array.Empty<object>());
        // Audit des accès du 28/11/2026 : la recherche par numéro d'utilisateur
        // permettait de parcourir les comptes (#1, #2…) : retirée.

        var users = await _db.Users.AsNoTracking()
            .Where(u => u.Id != me && !u.IsDeleted && u.IsActive &&
                        (u.Email.ToLower() == term ||
                         (u.Username != null && u.Username.ToLower() == term)))
            .Select(u => new { id = u.Id, firstName = u.FirstName, lastName = u.LastName, username = u.Username, role = u.Role, avatarUrl = u.AvatarUrl })
            .Take(5)
            .ToListAsync();
        return Ok(users);
    }

    public record AddGroupMembersRequest(List<int>? UserIds);

    /// <summary>Ajoute des membres à un groupe existant (administrateurs du groupe).</summary>
    [HttpPost("{id:entityref}/members")]
    public async Task<IActionResult> AddMembers([FromRoute(Name = "id")] string idRef, [FromBody] AddGroupMembersRequest req)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ChatGroups) is not { } id) return NotFound();
        var me = User.GetUserId();
        if (!await IsAdminAsync(id, me))
            return StatusCode(403, new { error = "Seuls les administrateurs du groupe peuvent ajouter des membres." });

        var requested = (req.UserIds ?? new List<int>()).Where(x => x != me).Distinct().ToList();
        if (requested.Count == 0) return BadRequest(new { error = "Aucun membre à ajouter." });

        var existing = await _db.ChatGroupMembers
            .Where(m => m.ChatGroupId == id && requested.Contains(m.UserId))
            .Select(m => m.UserId)
            .ToListAsync();
        var valid = await _db.Users.AsNoTracking()
            .Where(u => requested.Contains(u.Id) && !u.IsDeleted)
            .Select(u => u.Id)
            .ToListAsync();
        // Audit des accès du 30/11 (décision de Georges) : seules les personnes en relation avec
        // l'administrateur qui ajoute peuvent l'être ; les autres sont ignorées.
        var linked = await Backend.Services.GroupMemberRelations.LinkedAmongAsync(_db, me, valid);
        var toAdd = valid.Where(linked.Contains).Except(existing).ToList();
        var notLinked = valid.Count(v => !linked.Contains(v) && !existing.Contains(v));
        if (toAdd.Count == 0 && notLinked > 0)
            return StatusCode(403, new
            {
                error = "Tu ne peux ajouter que des personnes avec qui tu es déjà en relation (lien, classe, groupe ou conversation).",
                notLinked,
            });

        foreach (var uid in toAdd)
            _db.ChatGroupMembers.Add(new ChatGroupMember { ChatGroupId = id, UserId = uid, Role = "member" });
        await _db.SaveChangesAsync();

        return Ok(new { added = toAdd.Count, notLinked });
    }

    /// <summary>Mes groupes.</summary>
    [HttpGet("mine")]
    public async Task<IActionResult> GetMine()
    {
        var me = User.GetUserId();
        // Mes adhésions (groupe et rôle), puis une requête groupée par information : avant, trois requêtes par groupe.
        var mine = await _db.ChatGroupMembers.AsNoTracking().Where(m => m.UserId == me)
            .Select(m => new { m.ChatGroupId, m.Role }).ToListAsync();
        var groupIds = mine.Select(m => m.ChatGroupId).Distinct().ToList();
        var adminOf = mine.Where(m => m.Role == "admin").Select(m => m.ChatGroupId).ToHashSet();

        var groups = await _db.ChatGroups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).ToListAsync();
        var lastMessages = await LecturesGroupees.DernierMessageParGroupe(_db, groupIds).ToDictionaryAsync(m => m.ChatGroupId);
        var memberCounts = await LecturesGroupees.MembresParGroupe(_db, groupIds).ToDictionaryAsync(c => c.Key, c => c.Value);
        var result = new List<object>();
        foreach (var g in groups)
        {
            var lastMsg = lastMessages.GetValueOrDefault(g.Id);
            result.Add(new
            {
                id = g.Id, publicId = g.PublicId,
                name = g.Name,
                photoUrl = g.PhotoUrl,
                isAnnouncementOnly = g.IsAnnouncementOnly,
                isAdmin = adminOf.Contains(g.Id),
                memberCount = memberCounts.GetValueOrDefault(g.Id),
                lastMessage = lastMsg?.Content ?? (lastMsg != null ? "📎 Pièce jointe" : null),
                lastMessageAt = lastMsg?.CreatedAt,
            });
        }
        return Ok(result.OrderByDescending(r => (DateTime?)((dynamic)r).lastMessageAt ?? DateTime.MinValue));
    }

    /// <summary>Membres d'un groupe.</summary>
    [HttpGet("{id:entityref}/members")]
    public async Task<IActionResult> GetMembers([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ChatGroups) is not { } id) return NotFound();
        var me = User.GetUserId();
        if (!await IsMemberAsync(id, me)) return StatusCode(403, new { error = "Tu ne fais pas partie de ce groupe." });

        var members = await _db.ChatGroupMembers.AsNoTracking()
            .Include(m => m.User)
            .Where(m => m.ChatGroupId == id)
            .Select(m => new { m.UserId, Name = m.User != null ? $"{m.User.FirstName} {m.User.LastName}".Trim() : null, m.Role, m.User!.AvatarUrl })
            .ToListAsync();
        return Ok(members);
    }

    /// <summary>Messages d'un groupe (les épinglés en tête).</summary>
    [HttpGet("{id:entityref}/messages")]
    public async Task<IActionResult> GetMessages([FromRoute(Name = "id")] string idRef, [FromQuery] int page = 1, [FromQuery] int pageSize = 30)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ChatGroups) is not { } id) return NotFound();
        var me = User.GetUserId();
        if (!await IsMemberAsync(id, me)) return StatusCode(403, new { error = "Tu ne fais pas partie de ce groupe." });
        if (pageSize > 100) pageSize = 100;

        var messages = await _db.ChatGroupMessages.AsNoTracking()
            .Include(m => m.Sender)
            .Where(m => m.ChatGroupId == id)
            .OrderByDescending(m => m.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync();

        var mapped = messages.Select(m => new
        {
            id = m.Id, publicId = m.PublicId,
            senderId = m.SenderId,
            senderName = m.Sender != null ? $"{m.Sender.FirstName} {m.Sender.LastName}".Trim() : null,
            content = m.IsDeleted ? null : m.Content,
            type = m.Type,
            fileUrl = m.IsDeleted ? null : AttachmentLinks.ForReader(m.FileUrl, HttpContext?.RequestServices.GetService(typeof(IStorageService)) as IStorageService, HttpContext?.Request),
            fileName = m.FileName,
            isDeleted = m.IsDeleted,
            isPinned = m.IsPinned,
            isFromMe = m.SenderId == me,
            sentAt = m.CreatedAt,
        }).OrderBy(m => m.sentAt);

        return Ok(mapped);
    }

    /// <summary>Poste un message dans le groupe (bloqué pour un membre si le mode "Canal d'annonce" est actif).</summary>
    [HttpPost("{id:entityref}/messages")]
    public async Task<IActionResult> SendMessage([FromRoute(Name = "id")] string idRef, [FromBody] SendGroupMessageRequest req)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ChatGroups) is not { } id) return NotFound();
        var me = User.GetUserId();
        if (!await IsMemberAsync(id, me)) return StatusCode(403, new { error = "Tu ne fais pas partie de ce groupe." });
        if (ContentModeration.Check(req.Content) is { } refus) return ContentModeration.ToResult(refus);

        var group = await _db.ChatGroups.FindAsync(id);
        if (group == null) return NotFound();
        if (group.IsAnnouncementOnly && !await IsAdminAsync(id, me))
            return StatusCode(403, new { error = "Ce groupe est un canal d'annonce : seuls les administrateurs peuvent y écrire." });

        if (string.IsNullOrWhiteSpace(req.Content) && string.IsNullOrWhiteSpace(req.FileUrl))
            return BadRequest(new { error = "Message vide : ajoute du texte ou une pièce jointe." });

        var msg = new ChatGroupMessage
        {
            ChatGroupId = id,
            SenderId = me,
            Content = ContentSanitizer.CensorPhoneNumbers(req.Content),
            Type = string.IsNullOrWhiteSpace(req.Type) ? "text" : req.Type,
            FileUrl = req.FileUrl,
            FileName = req.FileName,
        };
        _db.ChatGroupMessages.Add(msg);
        await _db.SaveChangesAsync();
        await _tempsReel.MessageGroupeAsync(id, me, msg.Id);
        return Ok(new { id = msg.Id, publicId = msg.PublicId, sentAt = msg.CreatedAt });
    }

    /// <summary>Épingle/désépingle un message (créateur/admin uniquement).</summary>
    [HttpPost("{id:entityref}/messages/{messageId:entityref}/pin")]
    public async Task<IActionResult> TogglePin([FromRoute(Name = "id")] string idRef, [FromRoute(Name = "messageId")] string messageIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ChatGroups) is not { } id) return NotFound();
        if (await HttpContext.ResolveRefAsync(messageIdRef, db => db.ChatGroupMessages) is not { } messageId) return NotFound();
        var me = User.GetUserId();
        if (!await IsAdminAsync(id, me)) return StatusCode(403, new { error = "Seul un administrateur du groupe peut épingler un message." });

        var msg = await _db.ChatGroupMessages.FirstOrDefaultAsync(m => m.Id == messageId && m.ChatGroupId == id);
        if (msg == null) return NotFound();
        msg.IsPinned = !msg.IsPinned;
        await _db.SaveChangesAsync();
        await _tempsReel.MessageGroupeAsync(id, me, msg.Id, "epingle");
        return Ok(new { isPinned = msg.IsPinned });
    }

    /// <summary>Active/désactive le mode "Canal d'annonce" (créateur/admin uniquement).</summary>
    [HttpPut("{id:entityref}/announcement-mode")]
    public async Task<IActionResult> SetAnnouncementMode([FromRoute(Name = "id")] string idRef, [FromBody] SetAnnouncementModeRequest req)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ChatGroups) is not { } id) return NotFound();
        var me = User.GetUserId();
        if (!await IsAdminAsync(id, me)) return StatusCode(403, new { error = "Seul un administrateur du groupe peut changer ce paramètre." });

        var group = await _db.ChatGroups.FindAsync(id);
        if (group == null) return NotFound();
        group.IsAnnouncementOnly = req.Enabled;
        await _db.SaveChangesAsync();
        return Ok(new { isAnnouncementOnly = group.IsAnnouncementOnly });
    }
}
