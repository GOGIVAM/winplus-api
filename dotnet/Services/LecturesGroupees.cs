using Backend.Data;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>
/// Lectures groupées des listes de discussions : une requête pour toute la liste au lieu d'une (ou plusieurs) par
/// élément. Avant, la liste des groupes, celle des conversations et celle du support lançaient deux ou trois requêtes
/// par groupe ou par correspondant : 50 conversations faisaient plus de 100 allers-retours avec la base.
/// Chaque méthode renvoie une requête (IQueryable) pour que les tests vérifient sa traduction en SQL PostgreSQL.
/// </summary>
public static class LecturesGroupees
{
    /// <summary>Dernier message non supprimé de chaque groupe demandé.</summary>
    public static IQueryable<ChatGroupMessage> DernierMessageParGroupe(ApplicationDbContext db, List<int> groupIds) =>
        db.ChatGroupMessages.AsNoTracking()
            .Where(m => groupIds.Contains(m.ChatGroupId) && !m.IsDeleted)
            .GroupBy(m => m.ChatGroupId)
            .Select(g => g.OrderByDescending(m => m.CreatedAt).First());

    /// <summary>Nombre de membres de chaque groupe demandé (un groupe sans membre n'apparaît pas).</summary>
    public static IQueryable<KeyValuePair<int, int>> MembresParGroupe(ApplicationDbContext db, List<int> groupIds) =>
        db.ChatGroupMembers.AsNoTracking()
            .Where(m => groupIds.Contains(m.ChatGroupId))
            .GroupBy(m => m.ChatGroupId)
            .Select(g => new KeyValuePair<int, int>(g.Key, g.Count()));

    /// <summary>
    /// Dernier message visible de chaque conversation de <paramref name="me"/> avec les correspondants demandés :
    /// non supprimé, et un message programmé n'apparaît qu'une fois envoyé (sauf pour son auteur).
    /// </summary>
    public static IQueryable<DirectMessage> DernierMessageParCorrespondant(ApplicationDbContext db, int me, List<int> correspondants, DateTime now) =>
        db.DirectMessages.AsNoTracking()
            .Where(m => (m.FromUserId == me && correspondants.Contains(m.ToUserId)) ||
                        (m.ToUserId == me && correspondants.Contains(m.FromUserId)))
            .Where(m => !m.IsDeleted && (m.ScheduledSendAt == null || m.ScheduledSendAt <= now || m.FromUserId == me))
            .GroupBy(m => m.FromUserId == me ? m.ToUserId : m.FromUserId)
            .Select(g => g.OrderByDescending(m => m.CreatedAt).First());

    /// <summary>Messages non lus reçus par <paramref name="me"/>, par expéditeur.</summary>
    public static IQueryable<KeyValuePair<int, int>> NonLusParExpediteur(ApplicationDbContext db, int me, List<int> expediteurs) =>
        db.DirectMessages.AsNoTracking()
            .Where(m => m.ToUserId == me && expediteurs.Contains(m.FromUserId) && !m.IsRead)
            .GroupBy(m => m.FromUserId)
            .Select(g => new KeyValuePair<int, int>(g.Key, g.Count()));

    /// <summary>Dernier message échangé entre chaque utilisateur demandé et l'équipe admin (fil du support).</summary>
    public static IQueryable<DirectMessage> DernierMessageSupport(ApplicationDbContext db, List<int> adminIds, List<int> userIds) =>
        db.DirectMessages.AsNoTracking()
            .Where(m => (adminIds.Contains(m.ToUserId) && userIds.Contains(m.FromUserId)) ||
                        (adminIds.Contains(m.FromUserId) && userIds.Contains(m.ToUserId)))
            .GroupBy(m => adminIds.Contains(m.ToUserId) ? m.FromUserId : m.ToUserId)
            .Select(g => g.OrderByDescending(m => m.CreatedAt).First());

    /// <summary>Messages non lus envoyés à l'équipe admin, par utilisateur.</summary>
    public static IQueryable<KeyValuePair<int, int>> NonLusSupport(ApplicationDbContext db, List<int> adminIds, List<int> userIds) =>
        db.DirectMessages.AsNoTracking()
            .Where(m => adminIds.Contains(m.ToUserId) && userIds.Contains(m.FromUserId) && !m.IsRead)
            .GroupBy(m => m.FromUserId)
            .Select(g => new KeyValuePair<int, int>(g.Key, g.Count()));

    /// <summary>Nombre de consultations (historique d'apprentissage) de chaque épreuve demandée.</summary>
    public static IQueryable<KeyValuePair<int, int>> ConsultationsParEpreuve(ApplicationDbContext db, List<int> subjectIds) =>
        db.LearningHistories.AsNoTracking()
            .Where(l => subjectIds.Contains(l.SubjectId))
            .GroupBy(l => l.SubjectId)
            .Select(g => new KeyValuePair<int, int>(g.Key, g.Count()));

    /// <summary>Inscriptions et progression moyenne (inscriptions terminées avec un gain mesuré) de chaque révision.</summary>
    public static IQueryable<StatsRevision> StatsParRevision(ApplicationDbContext db, List<int> revisionIds) =>
        db.RevisionEnrollments.AsNoTracking()
            .Where(e => revisionIds.Contains(e.RevisionId))
            .GroupBy(e => e.RevisionId)
            .Select(g => new StatsRevision
            {
                RevisionId = g.Key,
                Inscrits = g.Count(),
                ProgressionMoyenne = g.Where(e => e.Status == "Completed" && e.ScoreImprovement.HasValue)
                    .Average(e => (double?)e.ScoreImprovement),
            });

    public sealed class StatsRevision
    {
        public int RevisionId { get; set; }
        public int Inscrits { get; set; }
        public double? ProgressionMoyenne { get; set; }
    }
}
