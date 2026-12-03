using Backend.Data;
using Backend.Models.Entities;
using Backend.Utils;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>
/// Placement des élèves dans les groupes d'un établissement et invitations nominatives (03/12/2026, étape 1.2 du
/// chantier des trois modes).
///
/// Une seule notion de groupe : la classe (école), la session (prépa) ou le groupe (tutorat) est un StudyGroup
/// appartenant à un compte de l'établissement. Le « groupe » saisi à l'import (InstitutionStudent.GroupName)
/// désigne ce même groupe par son nom : l'élève y est placé quand il confirme son rattachement (acceptation ou
/// saisie de son code), jamais avant (consentement, audit du 30/11, T19). Le groupe est créé s'il n'existe pas.
/// </summary>
public static class InstitutionEnrollment
{
    /// <summary>Compte de l'établissement qui porte les groupes créés automatiquement : titulaire du portefeuille,
    /// sinon créateur de l'établissement, sinon le plus ancien compte établissement.</summary>
    public static async Task<int?> GroupOwnerAsync(ApplicationDbContext db, int institutionId, CancellationToken ct = default)
    {
        var inst = await db.Institutions.AsNoTracking().Where(i => i.Id == institutionId)
            .Select(i => new { i.WalletOwnerUserId, i.CreatedByUserId }).FirstOrDefaultAsync(ct);
        var accounts = await db.Users.AsNoTracking()
            .Where(u => u.InstitutionId == institutionId && u.Role == "institution" && !u.IsDeleted)
            .OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(ct);
        if (inst?.WalletOwnerUserId is { } w && accounts.Contains(w)) return w;
        if (inst?.CreatedByUserId is { } c && accounts.Contains(c)) return c;
        return accounts.Count > 0 ? accounts[0] : null;
    }

    /// <summary>Place l'élève dans le groupe nommé [groupName] de l'établissement (créé au besoin). Sans nom ou sans
    /// compte établissement : rien. Renvoie l'identifiant du groupe.</summary>
    public static async Task<int?> PlaceInGroupAsync(ApplicationDbContext db, int institutionId, int studentId,
        string? groupName, string? level, CancellationToken ct = default)
    {
        var name = (groupName ?? string.Empty).Trim();
        if (name.Length == 0) return null;
        var accounts = await db.Users.AsNoTracking()
            .Where(u => u.InstitutionId == institutionId && u.Role == "institution" && !u.IsDeleted)
            .Select(u => u.Id).ToListAsync(ct);
        if (accounts.Count == 0) return null;
        var key = name.ToLower();
        var group = await db.StudyGroups
            .Where(g => accounts.Contains(g.OwnerId) && g.IsActive && g.Name.ToLower() == key)
            .OrderBy(g => g.Id).FirstOrDefaultAsync(ct);
        if (group == null)
        {
            var owner = await GroupOwnerAsync(db, institutionId, ct);
            if (owner == null) return null;
            group = new StudyGroup
            {
                OwnerId = owner.Value,
                Name = name,
                Subject = string.IsNullOrWhiteSpace(level) ? null : level.Trim(),
                JoinCode = await JoinCodes.GenerateUniqueAsync(db),
                IsActive = true,
            };
            db.StudyGroups.Add(group);
            await db.SaveChangesAsync(ct);
        }
        if (!await db.StudyGroupMembers.AnyAsync(m => m.StudyGroupId == group.Id && m.UserId == studentId, ct))
        {
            db.StudyGroupMembers.Add(new StudyGroupMember { StudyGroupId = group.Id, UserId = studentId, Role = "member" });
            await db.SaveChangesAsync(ct);
        }
        return group.Id;
    }

    /// <summary>Code d'invitation libre, sur l'alphabet des codes de groupe (sans caractères ambigus).</summary>
    public static async Task<string> NewInviteCodeAsync(ApplicationDbContext db, ISet<string>? reserved = null)
    {
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var code = JoinCodes.Generate();
            if (reserved != null && reserved.Contains(code)) continue;
            if (!await db.InstitutionInvites.AnyAsync(i => i.Code == code)) return code;
        }
        throw new InvalidOperationException("Impossible de tirer un code d'invitation libre.");
    }

    public static string NormalizeCode(string? code) =>
        new string((code ?? string.Empty).ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    public sealed record ClaimResult(string Outcome, string? InstitutionName = null, string? GroupName = null, string? StudentName = null);

    /// <summary>
    /// Saisie d'un code par l'élève ou le parent connecté. Issues : « student » (élève rattaché et placé),
    /// « parent » (parent relié, ou en attente de l'élève), « not_found », « already_used », « role ».
    /// </summary>
    public static async Task<ClaimResult> ClaimAsync(ApplicationDbContext db, IServiceProvider? services, int userId,
        string role, string? rawCode, CancellationToken ct = default)
    {
        var code = NormalizeCode(rawCode);
        if (code.Length != JoinCodes.Length) return new("not_found");
        var invite = await db.InstitutionInvites.Include(i => i.Institution)
            .FirstOrDefaultAsync(i => i.Code == code && i.IsActive && i.Institution != null && !i.Institution.IsDeleted, ct);
        if (invite == null) return new("not_found");
        var instName = invite.Institution!.Name;
        var now = DateTime.UtcNow;

        if (role == "student")
        {
            if (invite.StudentUserId != null && invite.StudentUserId != userId) return new("already_used");
            if (invite.StudentUserId == null)
            {
                invite.StudentUserId = userId;
                invite.StudentClaimedAt = now;
            }
            var link = await db.InstitutionStudents
                .FirstOrDefaultAsync(s => s.InstitutionId == invite.InstitutionId && s.StudentId == userId, ct);
            if (link == null)
            {
                link = new InstitutionStudent { InstitutionId = invite.InstitutionId, StudentId = userId };
                db.InstitutionStudents.Add(link);
            }
            link.Level = invite.Level ?? link.Level;
            link.GroupName = invite.GroupName ?? link.GroupName;
            link.MatriculeNumber = invite.Matricule ?? link.MatriculeNumber;
            link.IsActive = true;
            // Saisir son code vaut acceptation du rattachement (comme PUT institution-attachments/{id}/accept).
            link.ConfirmationStatus = InstitutionAttachmentStatuses.Accepted;
            link.RespondedAt ??= now;
            await db.SaveChangesAsync(ct);

            await Backend.Services.Entitlements.InstitutionLicenseService.For(db, services)
                .TryAutoAssignAsync(invite.InstitutionId, SeatKinds.Student, userId);
            await PlaceInGroupAsync(db, invite.InstitutionId, userId, invite.GroupName, invite.Level, ct);
            if (invite.ParentUserId is { } parentId) await LinkParentAsync(db, parentId, userId, ct);
            return new("student", instName, invite.GroupName, invite.StudentName);
        }

        if (role == "parent")
        {
            if (invite.ParentUserId != null && invite.ParentUserId != userId) return new("already_used");
            if (invite.ParentUserId == null)
            {
                invite.ParentUserId = userId;
                invite.ParentClaimedAt = now;
                await db.SaveChangesAsync(ct);
            }
            if (invite.StudentUserId is { } studentId) await LinkParentAsync(db, userId, studentId, ct);
            return new("parent", instName, invite.GroupName, invite.StudentName);
        }

        return new("role");
    }

    /// <summary>Lien parent-enfant accepté : les deux ont saisi le même code nominatif, distribué par l'établissement.</summary>
    private static async Task LinkParentAsync(ApplicationDbContext db, int parentId, int studentId, CancellationToken ct)
    {
        var link = await db.ParentStudentLinks.FirstOrDefaultAsync(l => l.ParentId == parentId && l.StudentId == studentId, ct);
        if (link == null)
        {
            db.ParentStudentLinks.Add(new ParentStudentLink
            {
                ParentId = parentId, StudentId = studentId, Status = "accepted", InitiatedBy = parentId,
            });
        }
        else if (link.Status != "accepted")
        {
            link.Status = "accepted";
            link.UpdatedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
    }
}
