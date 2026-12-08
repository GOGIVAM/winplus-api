using Backend.Controllers;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Utils;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>
/// Données d'un bulletin du mode École (08/12/2026, lot 4 étapes 13c/d/e) : rassemble la classe, ses élèves, les
/// colonnes de la période (séquence, trimestre ou année), les notes et les absences, puis calcule moyennes et rangs
/// avec <see cref="SchoolReportCalculator"/>. Sert l'écran de l'établissement, celui de l'élève et du parent, et le PDF.
/// </summary>
public static class SchoolReportCards
{
    public record StudentInfo(int Id, string Name, string? Matricule);

    public record Absences(int Total, int Justified, int Unjustified);

    public record Report(
        int InstitutionId, string InstitutionName, string? InstitutionCity, string? InstitutionPhone,
        int GroupId, string GroupName, string Year,
        int? PeriodId, string PeriodKind, string PeriodName,
        IReadOnlyList<string> Columns,
        IReadOnlyList<StudentInfo> Students,
        SchoolReportCalculator.Results Results,
        IReadOnlyDictionary<int, Absences>? AbsencesByStudent,
        DateTime? PublishedAt);

    /// <summary>Élèves de la classe au rattachement accepté (consentement, audit du 30/11), avec leur matricule.</summary>
    public static async Task<List<StudentInfo>> RosterAsync(ApplicationDbContext db, int groupId, int institutionId)
    {
        var members = await db.StudyGroupMembers.AsNoTracking()
            .Where(m => m.StudyGroupId == groupId && m.Role != InstitutionTeachersController.TeacherRole)
            .Select(m => m.UserId).ToListAsync();
        var accepted = await db.InstitutionStudents.AsNoTracking()
            .Where(s => s.InstitutionId == institutionId && members.Contains(s.StudentId) && s.IsActive
                     && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted)
            .Select(s => new { s.StudentId, s.MatriculeNumber }).ToListAsync();
        var ids = accepted.Select(a => a.StudentId).ToList();
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email }).ToListAsync();
        return users.Select(u =>
        {
            var full = $"{u.FirstName} {u.LastName}".Trim();
            var mat = accepted.FirstOrDefault(a => a.StudentId == u.Id)?.MatriculeNumber;
            return new StudentInfo(u.Id, string.IsNullOrWhiteSpace(full) ? u.Email : full, string.IsNullOrWhiteSpace(mat) ? null : mat.Trim());
        }).OrderBy(s => s.Name).ToList();
    }

    public static async Task<string?> ActiveYearAsync(ApplicationDbContext db, int iid) =>
        await db.SchoolYears.AsNoTracking()
            .Where(y => y.InstitutionId == iid && y.Status == SchoolYearStatuses.Active && !y.IsDeleted)
            .Select(y => y.Label).FirstOrDefaultAsync();

    /// <summary>Périodes d'une classe pour une année : ses périodes propres si elles existent, sinon celles de l'établissement.</summary>
    public static async Task<List<GradingPeriod>> PeriodsAsync(ApplicationDbContext db, int iid, int groupId, string year)
    {
        var own = await db.GradingPeriods.AsNoTracking()
            .Where(p => p.InstitutionId == iid && p.StudyGroupId == groupId && p.SchoolYear == year && !p.IsDeleted)
            .OrderBy(p => p.Kind).ThenBy(p => p.Ordinal).ToListAsync();
        if (own.Count > 0) return own;
        return await db.GradingPeriods.AsNoTracking()
            .Where(p => p.InstitutionId == iid && p.StudyGroupId == null && p.SchoolYear == year && !p.IsDeleted)
            .OrderBy(p => p.Kind).ThenBy(p => p.Ordinal).ToListAsync();
    }

    /// <summary>
    /// Construit le bulletin d'une classe. <paramref name="periodId"/> NULL = bilan annuel de <paramref name="year"/>.
    /// Null si la période n'appartient pas aux périodes de la classe pour cette année.
    /// </summary>
    public static async Task<Report?> BuildAsync(ApplicationDbContext db, int iid, int groupId, string year, int? periodId)
    {
        var periods = await PeriodsAsync(db, iid, groupId, year);
        if (periods.Count == 0) return null;
        var sequences = periods.Where(p => p.Kind == GradingPeriodKinds.Sequence).OrderBy(p => p.Ordinal).ToList();
        var terms = periods.Where(p => p.Kind == GradingPeriodKinds.Term).OrderBy(p => p.Ordinal).ToList();

        string kind, name;
        List<string> headers;
        List<IReadOnlyList<int>> columns;
        List<GradingPeriod> covered; // séquences couvertes (pour les dates d'absence)
        if (periodId is int pid)
        {
            var period = periods.FirstOrDefault(p => p.Id == pid);
            if (period == null) return null;
            kind = period.Kind;
            name = period.Name;
            if (period.Kind == GradingPeriodKinds.Term)
            {
                covered = sequences.Where(s => s.ParentPeriodId == period.Id).ToList();
                headers = covered.Select(s => s.Name).ToList();
                columns = covered.Select(s => (IReadOnlyList<int>)new[] { s.Id }).ToList();
            }
            else
            {
                covered = new List<GradingPeriod> { period };
                headers = new List<string> { period.Name };
                columns = new List<IReadOnlyList<int>> { new[] { period.Id } };
            }
        }
        else
        {
            kind = "annual";
            name = year;
            covered = sequences;
            if (terms.Count > 0)
            {
                headers = terms.Select(t => t.Name).ToList();
                columns = terms.Select(t => (IReadOnlyList<int>)sequences.Where(s => s.ParentPeriodId == t.Id).Select(s => s.Id).ToList()).ToList();
            }
            else
            {
                headers = sequences.Select(s => s.Name).ToList();
                columns = sequences.Select(s => (IReadOnlyList<int>)new[] { s.Id }).ToList();
            }
        }

        var institution = await db.Institutions.AsNoTracking().Where(i => i.Id == iid)
            .Select(i => new { i.Name, i.City, i.Phone }).FirstOrDefaultAsync();
        var groupName = await db.StudyGroups.AsNoTracking().Where(g => g.Id == groupId).Select(g => g.Name).FirstOrDefaultAsync() ?? "";
        var roster = await RosterAsync(db, groupId, iid);
        var studentIds = roster.Select(r => r.Id).ToList();
        var subjects = await db.SubjectCoefficients.AsNoTracking().Where(c => c.StudyGroupId == groupId)
            .OrderBy(c => c.Subject).Select(c => new SchoolReportCalculator.Subject(c.Subject, c.Coefficient)).ToListAsync();
        var seqIds = columns.SelectMany(c => c).Distinct().ToList();
        var grades = await db.SequenceGrades.AsNoTracking()
            .Where(g => seqIds.Contains(g.GradingPeriodId) && studentIds.Contains(g.StudentId))
            .Select(g => new SchoolReportCalculator.Grade(g.StudentId, g.Subject, g.GradingPeriodId, g.Score)).ToListAsync();
        var results = SchoolReportCalculator.Compute(subjects, studentIds, columns, grades);

        var absences = await AbsencesAsync(db, iid, groupId, year, periodId == null, covered, studentIds);
        var publishedAt = await db.SchoolReportPublications.AsNoTracking()
            .Where(p => p.StudyGroupId == groupId && p.SchoolYear == year && p.GradingPeriodId == periodId)
            .Select(p => (DateTime?)p.PublishedAt).FirstOrDefaultAsync();

        return new Report(iid, institution?.Name ?? "", institution?.City, institution?.Phone, groupId, groupName, year,
            periodId, kind, name, headers, roster, results, absences, publishedAt);
    }

    /// <summary>
    /// Absences de la période d'après l'appel (étape 14) : fenêtre = dates des séquences couvertes (ou de l'année
    /// pour le bilan annuel). Null si aucune date n'est connue : le bulletin n'affiche alors pas d'absences.
    /// </summary>
    private static async Task<Dictionary<int, Absences>?> AbsencesAsync(ApplicationDbContext db, int iid, int groupId,
        string year, bool annual, List<GradingPeriod> covered, List<int> studentIds)
    {
        DateTime? from = covered.Where(c => c.StartsOn != null).Select(c => c.StartsOn).Min();
        DateTime? to = covered.Where(c => c.EndsOn != null).Select(c => c.EndsOn).Max();
        if (annual)
        {
            var y = await db.SchoolYears.AsNoTracking().Where(s => s.InstitutionId == iid && s.Label == year && !s.IsDeleted)
                .Select(s => new { s.StartsOn, s.EndsOn }).FirstOrDefaultAsync();
            if (y != null) { from = y.StartsOn; to = y.EndsOn; }
        }
        if (from == null || to == null) return null;
        var start = DateTime.SpecifyKind(from.Value.Date, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(to.Value.Date.AddDays(1), DateTimeKind.Utc);
        var sessionIds = await db.ClassSessions.AsNoTracking()
            .Where(s => !s.IsDeleted && s.StudyGroupId == groupId && s.StartsAt >= start && s.StartsAt < end)
            .Select(s => s.Id).ToListAsync();
        var marks = sessionIds.Count == 0 ? new List<ClassAttendance>() : await db.ClassAttendance.AsNoTracking()
            .Where(a => sessionIds.Contains(a.ClassSessionId) && studentIds.Contains(a.StudentId)
                     && (a.Status == AttendanceStatuses.Absent || a.Status == AttendanceStatuses.Excused))
            .ToListAsync();
        return studentIds.ToDictionary(id => id, id =>
        {
            var mine = marks.Where(m => m.StudentId == id).ToList();
            var justified = mine.Count(m => m.Status == AttendanceStatuses.Excused || m.JustifiedAt != null);
            return new Absences(mine.Count, justified, mine.Count - justified);
        });
    }

    /// <summary>Résultat d'un élève sous forme d'objet de réponse (écrans de l'établissement, de l'élève et du parent).</summary>
    public static object StudentDto(Report r, SchoolReportCalculator.StudentResult s)
    {
        var info = r.Students.First(x => x.Id == s.StudentId);
        Absences? abs = null;
        r.AbsencesByStudent?.TryGetValue(s.StudentId, out abs);
        return new
        {
            studentId = s.StudentId, name = info.Name, matricule = info.Matricule,
            average = s.Average, totalCoefficients = s.TotalCoefficients, totalPoints = s.TotalPoints,
            rank = s.Rank, exAequo = s.ExAequo, appreciation = s.Appreciation, distinction = s.Distinction,
            absences = abs,
            subjects = s.Subjects.Select(x => new
            {
                subject = x.Subject, coefficient = x.Coefficient, average = x.Average, points = x.Points,
                rank = x.Rank, exAequo = x.ExAequo, columns = x.SequenceScores, appreciation = x.Appreciation,
            }),
        };
    }

    public static object ClassDto(Report r) => new
    {
        groupId = r.GroupId, groupName = r.GroupName, year = r.Year,
        period = new { id = r.PeriodId, kind = r.PeriodKind, name = r.PeriodName },
        columns = r.Columns,
        publishedAt = r.PublishedAt,
        stats = r.Results.Class,
        subjects = r.Results.Subjects,
    };
}
