using Backend.Utils;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Services.TempsReel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace Backend.Controllers;

/// <summary>
/// Cours en direct sur la visio WinPlus (lot 4 du plan temps réel, 24/11/2026) : Jitsi Meet auto-hébergé
/// sur visio.winplus.cm, accessible seulement avec un jeton JWT signé ici.
///
/// Deux types de séances :
///   seance  : séance d'enseignement en direct (<see cref="Session"/>, Type = live) ;
///             le professeur qui l'a créée anime, les élèves inscrits (gratuit ou payé) participent.
///   tutorat : réservation de répétiteur en ligne (<see cref="TutorBooking"/>, Mode = online,
///             individuelle ou de groupe) ; le répétiteur anime, les élèves participants suivent.
///
/// L'animateur reçoit le rôle de modérateur par son jeton (module token_affiliation côté Jitsi), quel que soit
/// l'ordre d'arrivée. Le jeton ne vaut que pour la salle de la séance et expire après sa fin.
///
/// Appel : la page signale arrivée, présence (chaque minute) et départ ; l'animateur voit la liste des élèves
/// attendus (présents, absents, minutes passées), tenue à jour par l'événement temps réel « visio-presence ».
///
/// Enregistrements : l'animateur enregistre dans Jitsi (enregistrement local), puis dépose le fichier ;
/// le navigateur l'envoie directement dans le stockage privé S3 (URL présignée, préfixe private/visio/).
/// Animateur et participants le revoient par un lien temporaire.
///
/// Configuration : Visio:Domain (visio.winplus.cm), Visio:AppId (winplus), Visio:AppSecret (secret partagé
/// avec Jitsi, variable d'environnement Visio__AppSecret). Sans secret, la visio est désactivée (503).
/// </summary>
[ApiController]
[Route("api/visio")]
[Authorize]
public class VisioController : ControllerBase
{
    /// <summary>Ouverture de la salle avant le début, et marge après la fin (débordement, questions).</summary>
    private static readonly TimeSpan OuvertureAvant = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MargeApres = TimeSpan.FromMinutes(60);
    /// <summary>Sans signal depuis ce délai, une présence est considérée terminée (onglet fermé, coupure).</summary>
    private static readonly TimeSpan SignalPerdu = TimeSpan.FromMinutes(3);
    /// <summary>Taille maximale d'un enregistrement déposé (2 h de 720p en WebM tiennent largement).</summary>
    private const long TailleMaxEnregistrement = 4L * 1024 * 1024 * 1024;
    private static readonly string[] TypesVideo = { "video/webm", "video/mp4", "video/x-matroska" };

    private static readonly string[] StatutsTutoratOuverts = { "confirmed", "completed" };
    private static readonly string[] InscriptionsValides = { "free", "paid" };
    /// <summary>Inscriptions montrées dans « mes cours » : valides, ou en attente de paiement (signalée, sans entrée).</summary>
    private static readonly string[] InscriptionsListees = { "free", "paid", "pending" };

    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _config;
    private readonly IStorageService _storage;
    private readonly ITempsReel _tempsReel;
    private readonly ILogger<VisioController> _logger;

    public VisioController(ApplicationDbContext db, IConfiguration config, IStorageService storage, ITempsReel tempsReel,
        ILogger<VisioController> logger)
    {
        _db = db; _config = config; _storage = storage; _tempsReel = tempsReel; _logger = logger;
    }

    // ───────────────────────── Accès à une séance ─────────────────────────

    /// <param name="Salle">Nom de salle imposé (entretien : clé aléatoire), sinon « winplus-{type}-{id} ».</param>
    /// <param name="Enregistrable">Enregistrements autorisés (jamais pour un entretien : pièce d'identité et visage à l'écran).</param>
    private sealed record Seance(string Titre, DateTime Debut, DateTime Fin, int AnimateurId, bool Animateur, IReadOnlyList<int> Participants,
        string? Salle = null, bool Enregistrable = true, TimeSpan? Ouverture = null, TimeSpan? Marge = null);

    private static bool TypeValide(string? type) => type is "seance" or "tutorat" or "entretien" or "rdv";

    /// <summary>
    /// Salle d'un rendez-vous parent-professeur : dérivée du secret de la visio, de l'identifiant et de la date de
    /// réservation. Imprévisible sans le secret, propre à chaque réservation (une nouvelle réservation, nouvelle salle),
    /// sans colonne en base.
    /// </summary>
    public static string SalleRendezVous(string? secret, int meetingId, DateTime reserveLe)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret ?? ""));
        var empreinte = hmac.ComputeHash(Encoding.UTF8.GetBytes($"rdv:{meetingId}:{DateTime.SpecifyKind(reserveLe, DateTimeKind.Utc).Ticks}"));
        return $"winplus-rdv-{meetingId}-{Convert.ToHexString(empreinte, 0, 12).ToLowerInvariant()}";
    }

    /// <summary>
    /// Rendez-vous parent-professeur en visio (30/11/2026), réservé et pas annulé : l'enseignant anime, le parent participe.
    /// Personne d'autre n'y entre, pas même l'enfant ; jamais enregistré (conversation privée sur un élève).
    /// Ouvert 15 min avant, fermé 30 min après la fin du créneau, comme l'entretien de vérification.
    /// </summary>
    private async Task<Seance?> SeanceRendezVous(int id, int me)
    {
        var m = await _db.ParentTeacherMeetings.AsNoTracking()
            .Where(x => x.Id == id && x.Status == "booked" && x.Slot != null && !x.Slot.IsDeleted && x.Slot.Mode == "visio")
            .Select(x => new { x.TeacherUserId, x.ParentUserId, x.CreatedAt, x.Slot!.StartsAt, x.Slot.DurationMinutes, ChildFirstName = x.Child != null ? x.Child.FirstName : null })
            .FirstOrDefaultAsync();
        if (m == null || (m.TeacherUserId != me && m.ParentUserId != me)) return null;
        var debut = DateTime.SpecifyKind(m.StartsAt, DateTimeKind.Utc);
        var fin = debut.AddMinutes(m.DurationMinutes > 0 ? m.DurationMinutes : 15);
        var titre = string.IsNullOrWhiteSpace(m.ChildFirstName) ? "Rendez-vous parent-professeur" : $"Rendez-vous parent-professeur : {m.ChildFirstName}";
        return new Seance(titre, debut, fin, m.TeacherUserId, m.TeacherUserId == me, new List<int> { m.ParentUserId },
            Salle: SalleRendezVous(_config["Visio:AppSecret"], id, m.CreatedAt), Enregistrable: false, Ouverture: OuvertureEntretien, Marge: MargeEntretien);
    }

    /// <summary>Entretien de vérification : salle ouverte 15 min avant, fermée 30 min après la fin prévue.</summary>
    private static readonly TimeSpan OuvertureEntretien = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan MargeEntretien = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Plan UUID : identifiant entier de la séance désignée par l'adresse (entier des anciens liens ou identifiant
    /// public). Null si la référence est invalide ou inconnue ; le contrôle d'accès de <see cref="Charger"/> suit.
    /// </summary>
    private async Task<int?> Resoudre(string type, string? brut)
    {
        if (!EntityRef.TryParse(brut, out var r)) return null;
        if (r.Id is int id) return id;
        return type switch
        {
            "seance" => await _db.Sessions.ResolveIdAsync(r),
            "tutorat" => await _db.TutorBookings.ResolveIdAsync(r),
            "entretien" => await _db.TutorVerificationInterviews.ResolveIdAsync(r),
            "rdv" => await _db.ParentTeacherMeetings.ResolveIdAsync(r),
            _ => null,
        };
    }

    /// <summary>La séance, si l'utilisateur l'anime ou y participe (sans contrôle d'horaire) ; sinon null.</summary>
    private async Task<Seance?> Charger(string type, int id, int me) => type switch
    {
        "seance" => await SeanceEnseignement(id, me),
        "tutorat" => await SeanceTutorat(id, me),
        "entretien" => await SeanceEntretien(id, me),
        "rdv" => await SeanceRendezVous(id, me),
        _ => null,
    };

    /// <summary>
    /// Entretien de vérification d'un tuteur (30/11/2026), planifié en visio et pas encore clos : le tuteur
    /// participe ; l'agent en charge (AgentUserId) anime. Depuis le 08/12/2026 (lot B de la visio), les autres
    /// administrateurs n'y entrent plus : pour remplacer un agent absent, on réassigne l'entretien. Seule voie de
    /// secours : le superadministrateur, qui entre comme animateur.
    /// Personne d'autre n'y entre. Annulé ou terminé, la clé de salle est vidée : plus aucun jeton.
    /// </summary>
    private async Task<Seance?> SeanceEntretien(int id, int me)
    {
        var i = await _db.TutorVerificationInterviews.AsNoTracking()
            .Where(x => x.Id == id && x.Format == TutorInterviewFormats.Video && x.Status == TutorInterviewStatuses.Scheduled
                && x.ScheduledAt != null && x.RoomKey != null)
            .Select(x => new { x.ScheduledAt, x.DurationMinutes, x.RoomKey, x.AgentUserId, TutorUserId = x.TutorProfile!.UserId })
            .FirstOrDefaultAsync();
        if (i == null) return null;
        var animateur = i.AgentUserId == me || User.IsSuperAdmin();
        if (!animateur && i.TutorUserId != me) return null;
        var debut = DateTime.SpecifyKind(i.ScheduledAt!.Value, DateTimeKind.Utc);
        var fin = debut.AddMinutes(i.DurationMinutes > 0 ? i.DurationMinutes : 45);
        return new Seance("Entretien de vérification", debut, fin, i.AgentUserId ?? me, animateur, new List<int> { i.TutorUserId },
            Salle: $"winplus-entretien-{id}-{i.RoomKey}", Enregistrable: false, Ouverture: OuvertureEntretien, Marge: MargeEntretien);
    }

    private async Task<Seance?> SeanceEnseignement(int id, int me)
    {
        var s = await _db.Sessions.AsNoTracking()
            .Where(x => x.Id == id && !x.IsDeleted && x.Type == "live" && x.Status != "cancelled")
            .Select(x => new { x.Title, x.StartDate, x.EndDate, x.CreatedBy }).FirstOrDefaultAsync();
        if (s == null || s.CreatedBy == null) return null;
        var inscrits = await _db.SessionEnrollments.AsNoTracking()
            .Where(e => e.SessionId == id && InscriptionsValides.Contains(e.PaymentStatus))
            .Select(e => e.StudentId).Distinct().ToListAsync();
        var animateur = s.CreatedBy == me;
        if (!animateur && !inscrits.Contains(me)) return null;
        return new Seance(s.Title, DateTime.SpecifyKind(s.StartDate, DateTimeKind.Utc), DateTime.SpecifyKind(s.EndDate, DateTimeKind.Utc),
            s.CreatedBy.Value, animateur, inscrits);
    }

    private async Task<Seance?> SeanceTutorat(int id, int me)
    {
        var b = await _db.TutorBookings.AsNoTracking()
            .Include(x => x.TutorProfile)
            .Include(x => x.Participants)
            .FirstOrDefaultAsync(x => x.Id == id && x.Mode == "online" && StatutsTutoratOuverts.Contains(x.Status));
        if (b?.TutorProfile == null) return null;
        var participants = b.Participants.Count > 0
            ? b.Participants.Select(p => p.StudentUserId).Distinct().ToList()
            : new List<int> { b.StudentUserId };
        var animateur = b.TutorProfile.UserId == me;
        if (!animateur && b.StudentUserId != me && !participants.Contains(me)) return null;
        // Même convention que TutorBookingService : date et heures de la réservation lues en UTC.
        var debut = b.SessionDate.ToDateTime(TimeOnly.FromTimeSpan(b.StartTime), DateTimeKind.Utc);
        var fin = b.SessionDate.ToDateTime(TimeOnly.FromTimeSpan(b.EndTime), DateTimeKind.Utc);
        var titre = string.IsNullOrWhiteSpace(b.Subject) ? "Séance de tutorat" : $"Tutorat : {b.Subject}";
        return new Seance(titre, debut, fin, b.TutorProfile.UserId, animateur, participants);
    }

    private NotFoundObjectResult Introuvable() => NotFound(new { success = false, error = "Séance introuvable." });

    // ───────────────────────── Jeton de la salle ─────────────────────────

    /// <summary>
    /// Jeton d'accès à la salle d'une séance. 404 si la séance n'existe pas ou si l'utilisateur n'y a pas accès
    /// (on ne révèle pas son existence), 409 si la salle n'est pas encore ou n'est plus ouverte.
    /// </summary>
    [HttpGet("jeton")]
    public async Task<IActionResult> Jeton([FromQuery] string type, [FromQuery(Name = "id")] string idRef)
    {
        var secret = _config["Visio:AppSecret"];
        if (string.IsNullOrWhiteSpace(secret))
            return StatusCode(503, new { success = false, error = "La visio n'est pas configurée." });

        var me = User.GetUserId();
        var id = TypeValide(type) ? await Resoudre(type, idRef) ?? 0 : 0;
        var seance = id > 0 ? await Charger(type, id, me) : null;
        if (seance == null) return Introuvable();

        var now = DateTime.UtcNow;
        var ouverture = seance.Ouverture ?? OuvertureAvant;
        var marge = seance.Marge ?? MargeApres;
        if (now < seance.Debut - ouverture)
            return Conflict(new { success = false, code = "pas_encore", ouverture = seance.Debut - ouverture,
                error = $"La salle ouvre {(int)ouverture.TotalMinutes} minutes avant le début de la séance." });
        if (now > seance.Fin + marge)
            return Conflict(new { success = false, code = "terminee", error = "Cette séance est terminée." });

        var utilisateur = await _db.Users.AsNoTracking().Where(u => u.Id == me)
            .Select(u => new { u.FirstName, u.LastName, u.Username, u.AvatarUrl }).FirstAsync();
        var nom = NomAffiche(utilisateur.FirstName, utilisateur.LastName, utilisateur.Username, me);

        var salle = seance.Salle ?? $"winplus-{type}-{id}";
        // Le jeton ne vaut pas plus longtemps que la salle reste ouverte (entretien : fin prévue + 30 min).
        var expiration = seance.Fin + marge + (seance.Salle == null ? TimeSpan.FromMinutes(30) : TimeSpan.Zero);
        var jeton = Signer(secret, salle, me, nom, utilisateur.AvatarUrl, seance.Animateur, seance.Animateur && seance.Enregistrable, now, expiration);

        return Ok(new
        {
            success = true,
            data = new
            {
                // Identifiant entier de la séance : la page de la salle s'en sert pour l'appel et les enregistrements.
                id,
                domaine = _config["Visio:Domain"] ?? "visio.winplus.cm",
                salle,
                jeton,
                moderateur = seance.Animateur,
                enregistrable = seance.Enregistrable,
                titre = seance.Titre,
                debut = seance.Debut,
                fin = seance.Fin,
                nom,
            },
        });
    }

    private static string NomAffiche(string? prenom, string? nom, string? username, int id)
    {
        var complet = $"{prenom} {nom}".Trim();
        return complet.Length > 0 ? complet : username ?? $"Utilisateur {id}";
    }

    // ───────────────────────── Appel (présences) ─────────────────────────

    public sealed class PresenceRequest
    {
        public string Type { get; set; } = "";
        public int Id { get; set; }
        /// <summary>arrivee | present | depart</summary>
        public string Evenement { get; set; } = "";
        /// <summary>Id renvoyé par l'arrivée, pour les signaux suivants.</summary>
        public int? PresenceId { get; set; }
    }

    /// <summary>Signal de présence dans la salle (arrivée, toujours là chaque minute, départ).</summary>
    [HttpPost("presence")]
    public async Task<IActionResult> Presence([FromBody] PresenceRequest req)
    {
        if (!TypeValide(req.Type) || req.Evenement is not ("arrivee" or "present" or "depart"))
            return BadRequest(new { success = false, error = "Signal de présence invalide." });
        var me = User.GetUserId();
        var seance = await Charger(req.Type, req.Id, me);
        if (seance == null) return Introuvable();
        var now = DateTime.UtcNow;
        // Hors de la fenêtre où la salle est ouverte (et où un jeton peut être délivré), rien n'est compté.
        // Seule exception : le départ d'une présence déjà ouverte, daté au plus tard à la fermeture de la salle.
        var fermeture = seance.Fin + (seance.Marge ?? MargeApres);
        var ouverte = now >= seance.Debut - (seance.Ouverture ?? OuvertureAvant) && now <= fermeture;
        if (!ouverte && !(req.Evenement == "depart" && req.PresenceId is int && now > fermeture))
            return Conflict(new { success = false, code = "hors_fenetre", error = "La salle est fermée : présence non comptée." });
        if (now > fermeture) now = fermeture;

        VisioPresence? p = null;
        if (req.PresenceId is int pid)
            p = await _db.VisioPresences.FirstOrDefaultAsync(x => x.Id == pid && x.UserId == me && x.Type == req.Type && x.RefId == req.Id);

        if (req.Evenement == "arrivee" || p == null)
        {
            if (req.Evenement == "depart") return Ok(new { success = true, data = new { presenceId = (int?)null } });
            p = new VisioPresence { Type = req.Type, RefId = req.Id, UserId = me, IsHost = seance.Animateur, JoinedAt = now, LastSeenAt = now };
            _db.VisioPresences.Add(p);
        }
        else
        {
            p.LastSeenAt = now;
            if (req.Evenement == "depart") p.LeftAt = now;
            else p.LeftAt = null;
        }
        await _db.SaveChangesAsync();

        if (!seance.Animateur && req.Evenement != "present")
            await _tempsReel.VisioPresenceAsync(seance.AnimateurId, req.Type, req.Id, me, req.Evenement);

        return Ok(new { success = true, data = new { presenceId = p.Id } });
    }

    /// <summary>Appel de la séance (animateur seulement) : élèves attendus, présents maintenant, minutes passées.</summary>
    [HttpGet("presences")]
    public async Task<IActionResult> Presences([FromQuery] string type, [FromQuery] int id)
    {
        var me = User.GetUserId();
        var seance = TypeValide(type) ? await Charger(type, id, me) : null;
        if (seance == null || !seance.Animateur) return Introuvable();
        var now = DateTime.UtcNow;

        var passages = await _db.VisioPresences.AsNoTracking()
            .Where(x => x.Type == type && x.RefId == id && !x.IsHost)
            .Select(x => new { x.UserId, x.JoinedAt, x.LastSeenAt, x.LeftAt }).ToListAsync();
        var ids = seance.Participants.Union(passages.Select(x => x.UserId)).Distinct().ToList();
        var noms = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Username, u.AvatarUrl }).ToListAsync();

        var liste = ids.Select(uid =>
        {
            var siens = passages.Where(x => x.UserId == uid).ToList();
            var u = noms.FirstOrDefault(n => n.Id == uid);
            var present = siens.Any(x => x.LeftAt == null && now - x.LastSeenAt < SignalPerdu);
            // Chaque passage se termine à son départ, sinon maintenant si le signal est récent, sinon au dernier signal.
            var minutes = siens.Sum(x => ((x.LeftAt ?? (now - x.LastSeenAt < SignalPerdu ? now : x.LastSeenAt)) - x.JoinedAt).TotalMinutes);
            return new
            {
                userId = uid,
                nom = u == null ? $"Utilisateur {uid}" : NomAffiche(u.FirstName, u.LastName, u.Username, uid),
                avatarUrl = u?.AvatarUrl,
                attendu = seance.Participants.Contains(uid),
                present,
                venu = siens.Count > 0,
                premiereArrivee = siens.Count > 0 ? siens.Min(x => x.JoinedAt) : (DateTime?)null,
                minutes = (int)Math.Round(Math.Max(0, minutes)),
            };
        })
        .OrderByDescending(x => x.present).ThenByDescending(x => x.venu).ThenBy(x => x.nom)
        .ToList();

        return Ok(new { success = true, data = new { attendus = seance.Participants.Count, presents = liste.Count(x => x.present), venus = liste.Count(x => x.venu), liste } });
    }

    // ───────────────────────── Enregistrements ─────────────────────────

    private string BucketPrive => string.IsNullOrWhiteSpace(_config["Storage:PrivateBucket"]) ? _storage.Bucket : _config["Storage:PrivateBucket"]!;

    public sealed class DepotRequest
    {
        public string Type { get; set; } = "";
        public int Id { get; set; }
        public string FileName { get; set; } = "";
        public string ContentType { get; set; } = "video/webm";
        public long SizeBytes { get; set; }
    }

    /// <summary>Prépare le dépôt d'un enregistrement (animateur) : URL S3 présignée d'envoi direct.</summary>
    [HttpPost("enregistrements/depot")]
    public async Task<IActionResult> PreparerDepot([FromBody] DepotRequest req)
    {
        var me = User.GetUserId();
        var seance = TypeValide(req.Type) ? await Charger(req.Type, req.Id, me) : null;
        if (seance == null || !seance.Animateur) return Introuvable();
        if (!seance.Enregistrable)
            return BadRequest(new { success = false, error = "Cette séance ne peut pas être enregistrée." });
        var contentType = (req.ContentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        if (!TypesVideo.Contains(contentType))
            return BadRequest(new { success = false, error = "Format non pris en charge : déposez une vidéo WebM ou MP4." });
        if (req.SizeBytes <= 0 || req.SizeBytes > TailleMaxEnregistrement)
            return BadRequest(new { success = false, error = "Fichier vide ou trop volumineux (4 Go au plus)." });
        if (!await _storage.IsS3ReadyAsync())
            return StatusCode(503, new { success = false, error = "Stockage indisponible pour l'instant. Réessayez dans quelques minutes." });

        var ext = contentType switch { "video/mp4" => ".mp4", "video/x-matroska" => ".mkv", _ => ".webm" };
        var cle = $"private/visio/{req.Type}-{req.Id}/{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}{ext}";
        using var s3 = _storage.CreateS3Client();
        var url = s3.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = BucketPrive,
            Key = cle,
            Verb = HttpVerb.PUT,
            ContentType = contentType,
            Expires = DateTime.UtcNow.AddHours(3),
        });
        return Ok(new { success = true, data = new { url, cle, contentType } });
    }

    public sealed class EnregistrementRequest
    {
        public string Type { get; set; } = "";
        public int Id { get; set; }
        public string Cle { get; set; } = "";
        public string FileName { get; set; } = "";
    }

    /// <summary>Enregistre un dépôt terminé (animateur) : vérifie l'objet dans S3, puis le rattache à la séance.</summary>
    [HttpPost("enregistrements")]
    public async Task<IActionResult> AjouterEnregistrement([FromBody] EnregistrementRequest req)
    {
        var me = User.GetUserId();
        var seance = TypeValide(req.Type) ? await Charger(req.Type, req.Id, me) : null;
        if (seance == null || !seance.Animateur) return Introuvable();
        if (!seance.Enregistrable)
            return BadRequest(new { success = false, error = "Cette séance ne peut pas être enregistrée." });
        if (!req.Cle.StartsWith($"private/visio/{req.Type}-{req.Id}/", StringComparison.Ordinal) || req.Cle.Contains(".."))
            return BadRequest(new { success = false, error = "Dépôt invalide." });

        GetObjectMetadataResponse meta;
        try
        {
            using var s3 = _storage.CreateS3Client();
            meta = await s3.GetObjectMetadataAsync(BucketPrive, req.Cle);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return BadRequest(new { success = false, error = "Le fichier n'est pas arrivé dans le stockage. Recommencez le dépôt." });
        }
        catch (AmazonS3Exception ex)
        {
            // Droits S3 du serveur insuffisants ou stockage indisponible : message clair plutôt qu'une erreur 500.
            _logger.LogWarning(ex, "Visio : vérification de l'enregistrement {Cle} impossible", req.Cle);
            return StatusCode(503, new { success = false, error = "Stockage indisponible pour l'instant. Réessayez dans quelques minutes." });
        }

        var nomFichier = Path.GetFileName(string.IsNullOrWhiteSpace(req.FileName) ? req.Cle : req.FileName);
        if (nomFichier.Length > 200) nomFichier = nomFichier[^200..];
        var e = new VisioEnregistrement
        {
            Type = req.Type, RefId = req.Id, UploadedByUserId = me, StorageKey = req.Cle, FileName = nomFichier,
            ContentType = meta.Headers.ContentType ?? "video/webm", SizeBytes = meta.ContentLength,
        };
        _db.VisioEnregistrements.Add(e);
        await _db.SaveChangesAsync();
        return Ok(new { success = true, data = new { e.Id } });
    }

    /// <summary>Enregistrements d'une séance (animateur et participants), avec un lien de lecture valable 6 h.</summary>
    [HttpGet("enregistrements")]
    public async Task<IActionResult> Enregistrements([FromQuery] string type, [FromQuery(Name = "id")] string idRef)
    {
        var me = User.GetUserId();
        var id = TypeValide(type) ? await Resoudre(type, idRef) ?? 0 : 0;
        var seance = id > 0 ? await Charger(type, id, me) : null;
        if (seance == null) return Introuvable();
        var liste = await _db.VisioEnregistrements.AsNoTracking()
            .Where(x => x.Type == type && x.RefId == id && !x.IsDeleted)
            .OrderBy(x => x.CreatedAt).ToListAsync();
        using var s3 = liste.Count > 0 ? _storage.CreateS3Client() : null;
        var data = liste.Select(x => new
        {
            x.Id, x.FileName, x.ContentType, x.SizeBytes, x.CreatedAt,
            url = s3!.GetPreSignedURL(new GetPreSignedUrlRequest
            {
                BucketName = BucketPrive, Key = x.StorageKey, Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddHours(6),
            }),
        }).ToList();
        return Ok(new { success = true, data = new { id, titre = seance.Titre, animateur = seance.Animateur, liste = data } });
    }

    /// <summary>Supprime un enregistrement (animateur), fichier compris.</summary>
    [HttpDelete("enregistrements/{enregistrementId:entityref}")]
    public async Task<IActionResult> SupprimerEnregistrement([FromRoute(Name = "enregistrementId")] string enregistrementIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(enregistrementIdRef, db => db.VisioEnregistrements) is not { } enregistrementId) return NotFound();
        var me = User.GetUserId();
        var e = await _db.VisioEnregistrements.FirstOrDefaultAsync(x => x.Id == enregistrementId && !x.IsDeleted);
        if (e == null) return Introuvable();
        var seance = await Charger(e.Type, e.RefId, me);
        if (seance == null || !seance.Animateur) return Introuvable();
        e.IsDeleted = true;
        await _db.SaveChangesAsync();
        try
        {
            using var s3 = _storage.CreateS3Client();
            await s3.DeleteObjectAsync(BucketPrive, e.StorageKey);
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Visio : fichier d'enregistrement {Cle} non supprimé", e.StorageKey); }
        return Ok(new { success = true });
    }

    // ───────────────────────── Mes cours en direct ─────────────────────────

    private string Etat(DateTime debut, DateTime fin, DateTime now) =>
        now < debut - OuvertureAvant ? "a_venir" : now > fin + MargeApres ? "terminee" : "ouverte";

    /// <summary>
    /// Cours en direct de l'utilisateur (30 jours passés, 90 à venir), tous rôles confondus : séances qu'il anime
    /// (professeur, répétiteur), séances qu'il suit (inscriptions, réservations en ligne), et pour un parent
    /// celles de ses enfants liés (consultation seulement : seul l'élève entre dans la salle).
    /// Même liste pour le site et l'application mobile.
    /// </summary>
    [HttpGet("mes-cours")]
    public async Task<IActionResult> MesCours()
    {
        var me = User.GetUserId();
        var now = DateTime.UtcNow;
        var depuis = now.AddDays(-30);
        var jusqua = now.AddDays(90);
        var dateDepuis = DateOnly.FromDateTime(depuis);
        var dateJusqua = DateOnly.FromDateTime(jusqua);

        var enfants = await _db.ParentStudentLinks.AsNoTracking()
            .Where(l => l.ParentId == me && l.Status == "accepted").Select(l => l.StudentId).ToListAsync();
        var eleves = enfants.Append(me).ToList();

        // Séances d'enseignement : animées par moi, ou suivies par moi ou mes enfants.
        var seances = await _db.Sessions.AsNoTracking()
            .Where(s => !s.IsDeleted && s.Type == "live" && s.Status != "cancelled" && s.EndDate >= depuis && s.StartDate <= jusqua
                && (s.CreatedBy == me || _db.SessionEnrollments.Any(e => e.SessionId == s.Id && eleves.Contains(e.StudentId) && InscriptionsListees.Contains(e.PaymentStatus))))
            .Select(s => new { s.Id, s.PublicId, s.Title, s.Subject, s.StartDate, s.EndDate, s.CreatedBy })
            .ToListAsync();
        var idsSeances = seances.Select(s => s.Id).ToList();
        var inscriptions = await _db.SessionEnrollments.AsNoTracking()
            .Where(e => idsSeances.Contains(e.SessionId) && eleves.Contains(e.StudentId) && InscriptionsListees.Contains(e.PaymentStatus))
            .Select(e => new { e.SessionId, e.StudentId, e.PaymentStatus }).ToListAsync();

        // Tutorats en ligne : comme répétiteur, ou comme participant (moi ou mes enfants).
        var tutorats = await _db.TutorBookings.AsNoTracking()
            .Include(b => b.TutorProfile).Include(b => b.Participants)
            .Where(b => b.Mode == "online" && StatutsTutoratOuverts.Contains(b.Status)
                && b.SessionDate >= dateDepuis && b.SessionDate <= dateJusqua
                && ((b.TutorProfile != null && b.TutorProfile.UserId == me) || eleves.Contains(b.StudentUserId)
                    || b.Participants.Any(p => eleves.Contains(p.StudentUserId))))
            .ToListAsync();

        var idsUtilisateurs = seances.Where(s => s.CreatedBy != null).Select(s => s.CreatedBy!.Value)
            .Concat(tutorats.Where(b => b.TutorProfile != null).Select(b => b.TutorProfile!.UserId))
            .Concat(enfants).Distinct().ToList();
        var noms = await _db.Users.AsNoTracking().Where(u => idsUtilisateurs.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Username }).ToListAsync();
        string Nom(int? id) { var u = noms.FirstOrDefault(n => n.Id == id); return u == null ? "" : NomAffiche(u.FirstName, u.LastName, u.Username, u.Id); }

        var idsTutorats = tutorats.Select(b => b.Id).ToList();
        var nbEnreg = await _db.VisioEnregistrements.AsNoTracking()
            .Where(x => !x.IsDeleted && ((x.Type == "seance" && idsSeances.Contains(x.RefId)) || (x.Type == "tutorat" && idsTutorats.Contains(x.RefId))))
            .GroupBy(x => new { x.Type, x.RefId }).Select(g => new { g.Key.Type, g.Key.RefId, N = g.Count() }).ToListAsync();
        int Enreg(string type, int id) => nbEnreg.FirstOrDefault(x => x.Type == type && x.RefId == id)?.N ?? 0;

        var liste = new List<object>();
        foreach (var s in seances)
        {
            var debut = DateTime.SpecifyKind(s.StartDate, DateTimeKind.Utc);
            var fin = DateTime.SpecifyKind(s.EndDate, DateTimeKind.Utc);
            var mienne = inscriptions.FirstOrDefault(e => e.SessionId == s.Id && e.StudentId == me);
            var enfant = inscriptions.FirstOrDefault(e => e.SessionId == s.Id && enfants.Contains(e.StudentId));
            var role = s.CreatedBy == me ? "animateur" : mienne != null ? "participant" : "enfant";
            var paiement = role == "participant" ? mienne!.PaymentStatus : role == "enfant" ? enfant?.PaymentStatus : null;
            liste.Add(new
            {
                type = "seance", id = s.Id, publicId = s.PublicId, titre = s.Title, matiere = s.Subject, debut, fin, role,
                animateur = Nom(s.CreatedBy), enfant = role == "enfant" ? Nom(enfant?.StudentId) : null,
                enAttentePaiement = paiement == "pending",
                etat = Etat(debut, fin, now), enregistrements = Enreg("seance", s.Id),
            });
        }
        foreach (var b in tutorats)
        {
            var debut = b.SessionDate.ToDateTime(TimeOnly.FromTimeSpan(b.StartTime), DateTimeKind.Utc);
            var fin = b.SessionDate.ToDateTime(TimeOnly.FromTimeSpan(b.EndTime), DateTimeKind.Utc);
            var participants = b.Participants.Select(p => p.StudentUserId).Append(b.StudentUserId).ToList();
            var role = b.TutorProfile?.UserId == me ? "animateur" : participants.Contains(me) ? "participant" : "enfant";
            liste.Add(new
            {
                type = "tutorat", id = b.Id, publicId = b.PublicId, titre = string.IsNullOrWhiteSpace(b.Subject) ? "Séance de tutorat" : $"Tutorat : {b.Subject}",
                matiere = b.Subject, debut, fin, role,
                animateur = Nom(b.TutorProfile?.UserId), enfant = role == "enfant" ? Nom(participants.FirstOrDefault(enfants.Contains)) : null,
                enAttentePaiement = false,
                etat = b.Status == "confirmed" ? Etat(debut, fin, now) : "terminee", enregistrements = Enreg("tutorat", b.Id),
            });
        }

        // Entretiens de vérification en visio (30/11/2026) : le répétiteur convoqué, et l'agent qui les mène.
        var entretiens = await _db.TutorVerificationInterviews.AsNoTracking()
            .Where(x => x.Format == TutorInterviewFormats.Video && x.Status == TutorInterviewStatuses.Scheduled && x.RoomKey != null
                && x.ScheduledAt != null && x.ScheduledAt >= depuis && x.ScheduledAt <= jusqua
                && (x.AgentUserId == me || x.TutorProfile!.UserId == me))
            .Select(x => new { x.Id, x.PublicId, x.ScheduledAt, x.DurationMinutes, x.AgentUserId, TutorUserId = x.TutorProfile!.UserId })
            .ToListAsync();
        if (entretiens.Count > 0)
        {
            var idsEntretien = entretiens.SelectMany(x => new[] { x.TutorUserId, x.AgentUserId ?? 0 }).Distinct().ToList();
            var nomsEntretien = await _db.Users.AsNoTracking().Where(u => idsEntretien.Contains(u.Id))
                .Select(u => new { u.Id, u.FirstName, u.LastName, u.Username }).ToListAsync();
            string NomE(int? id) { var u = nomsEntretien.FirstOrDefault(n => n.Id == id); return u == null ? "" : NomAffiche(u.FirstName, u.LastName, u.Username, u.Id); }
            foreach (var x in entretiens)
            {
                var debut = DateTime.SpecifyKind(x.ScheduledAt!.Value, DateTimeKind.Utc);
                var fin = debut.AddMinutes(x.DurationMinutes > 0 ? x.DurationMinutes : 45);
                var etat = now < debut - OuvertureEntretien ? "a_venir" : now > fin + MargeEntretien ? "terminee" : "ouverte";
                liste.Add(new
                {
                    type = "entretien", id = x.Id, publicId = x.PublicId, titre = "Entretien de vérification", matiere = (string?)null, debut, fin,
                    role = x.TutorUserId == me ? "participant" : "animateur",
                    animateur = NomE(x.AgentUserId), enfant = (string?)null,
                    enAttentePaiement = false, etat, enregistrements = 0,
                });
            }
        }

        // Rendez-vous parent-professeur en visio (30/11/2026) : l'enseignant et le parent.
        var rdvs = await _db.ParentTeacherMeetings.AsNoTracking()
            .Where(x => x.Status == "booked" && (x.TeacherUserId == me || x.ParentUserId == me)
                && x.Slot != null && !x.Slot.IsDeleted && x.Slot.Mode == "visio" && x.Slot.StartsAt >= depuis && x.Slot.StartsAt <= jusqua)
            .Select(x => new
            {
                x.Id, x.PublicId, x.TeacherUserId, x.Slot!.StartsAt, x.Slot.DurationMinutes,
                Teacher = x.Teacher != null ? (x.Teacher.FirstName + " " + x.Teacher.LastName).Trim() : "",
                Parent = x.Parent != null ? (x.Parent.FirstName + " " + x.Parent.LastName).Trim() : "",
                Child = x.Child != null ? x.Child.FirstName : null,
            })
            .ToListAsync();
        foreach (var x in rdvs)
        {
            var debut = DateTime.SpecifyKind(x.StartsAt, DateTimeKind.Utc);
            var fin = debut.AddMinutes(x.DurationMinutes > 0 ? x.DurationMinutes : 15);
            var etat = now < debut - OuvertureEntretien ? "a_venir" : now > fin + MargeEntretien ? "terminee" : "ouverte";
            var enseignant = x.TeacherUserId == me;
            liste.Add(new
            {
                type = "rdv", id = x.Id, publicId = x.PublicId,
                titre = string.IsNullOrWhiteSpace(x.Child) ? "Rendez-vous parent-professeur" : $"Rendez-vous parent-professeur : {x.Child}",
                matiere = (string?)null, debut, fin,
                role = enseignant ? "animateur" : "participant",
                animateur = enseignant ? x.Parent : x.Teacher, enfant = (string?)null,
                enAttentePaiement = false, etat, enregistrements = 0,
            });
        }

        var tries = liste.Cast<dynamic>()
            .OrderBy(x => x.etat == "ouverte" ? 0 : x.etat == "a_venir" ? 1 : 2)
            .ThenBy(x => x.etat == "terminee" ? -((DateTime)x.debut).Ticks : ((DateTime)x.debut).Ticks)
            .ToList();
        return Ok(new { success = true, data = tries });
    }

    /// <summary>
    /// Fiche d'une séance d'enseignement en direct pour tout utilisateur connecté (lien partagé /sessions/:id) :
    /// de quoi s'inscrire puis entrer dans la salle. Ne renvoie ni recettes ni transcription.
    /// </summary>
    [HttpGet("seance/{id:entityref}")]
    public async Task<IActionResult> FicheSeance([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Sessions) is not { } id) return NotFound();
        var me = User.GetUserId();
        var s = await _db.Sessions.AsNoTracking()
            .Where(x => x.Id == id && !x.IsDeleted && x.Type == "live")
            .Select(x => new { x.Id, x.PublicId, x.Title, x.Description, x.Subject, x.Level, x.StartDate, x.EndDate, x.DurationMinutes,
                x.MaxParticipants, x.IsFree, x.PriceXaf, x.Status, x.CreatedBy, x.ExternalLink })
            .FirstOrDefaultAsync();
        if (s == null) return Introuvable();
        var inscrits = await _db.SessionEnrollments.AsNoTracking().CountAsync(e => e.SessionId == id && e.PaymentStatus != "refunded" && e.PaymentStatus != "failed");
        var mienne = await _db.SessionEnrollments.AsNoTracking().Where(e => e.SessionId == id && e.StudentId == me)
            .Select(e => e.PaymentStatus).FirstOrDefaultAsync();
        var prof = await _db.Users.AsNoTracking().Where(u => u.Id == s.CreatedBy)
            .Select(u => new { u.FirstName, u.LastName, u.Username, u.AvatarUrl }).FirstOrDefaultAsync();
        var debut = DateTime.SpecifyKind(s.StartDate, DateTimeKind.Utc);
        var fin = DateTime.SpecifyKind(s.EndDate, DateTimeKind.Utc);
        var monRole = s.CreatedBy == me ? "animateur"
            : mienne is "free" or "paid" ? "inscrit"
            : mienne == "pending" ? "paiement_en_attente"
            : "aucun";
        var gratuit = s.IsFree || s.PriceXaf is not > 0;
        return Ok(new
        {
            success = true,
            data = new
            {
                s.Id, publicId = s.PublicId, titre = s.Title, description = s.Description, matiere = s.Subject, niveau = s.Level, debut, fin,
                dureeMinutes = s.DurationMinutes, gratuit, prixXaf = gratuit ? null : s.PriceXaf,
                placesRestantes = s.MaxParticipants.HasValue ? Math.Max(0, s.MaxParticipants.Value - inscrits) : (int?)null,
                inscrits, statut = s.Status, annulee = s.Status == "cancelled",
                lienExterne = monRole is "animateur" or "inscrit" ? s.ExternalLink : null,
                professeur = prof == null ? null : new { nom = NomAffiche(prof.FirstName, prof.LastName, prof.Username, s.CreatedBy ?? 0), avatarUrl = prof.AvatarUrl },
                monRole,
                etat = s.Status == "cancelled" ? "annulee" : Etat(debut, fin, DateTime.UtcNow),
            },
        });
    }

    // ───────────────────────── Signature du jeton ─────────────────────────

    /// <summary>
    /// Jeton au format attendu par Jitsi (prosody mod_auth_token, HS256).
    /// context.features : seul l'animateur d'une séance enregistrable peut enregistrer ; diffusion en direct,
    /// transcription et appels sortants fermés à tous. Jitsi n'applique ces droits que si sa configuration
    /// contient enableFeaturesBasedOnToken: true (visio.winplus.cm, à poser avec l'accord de Georges).
    /// </summary>
    private string Signer(string secret, string salle, int userId, string nom, string? avatar, bool moderateur,
        bool enregistrement, DateTime maintenant, DateTime expiration)
    {
        var appId = _config["Visio:AppId"] ?? "winplus";
        var contexte = new Dictionary<string, object?>
        {
            ["user"] = new Dictionary<string, object?>
            {
                ["id"] = userId.ToString(),
                ["name"] = nom,
                ["avatar"] = string.IsNullOrWhiteSpace(avatar) ? null : avatar,
                ["moderator"] = moderateur,
                ["affiliation"] = moderateur ? "owner" : "member",
            },
            ["features"] = new Dictionary<string, object?>
            {
                ["recording"] = enregistrement ? "true" : "false",
                ["livestreaming"] = "false",
                ["transcription"] = "false",
                ["outbound-call"] = "false",
                ["sip-outbound-call"] = "false",
            },
        };
        var payload = new Dictionary<string, object?>
        {
            ["iss"] = appId,
            ["aud"] = "jitsi",
            ["sub"] = "*",
            ["room"] = salle,
            ["nbf"] = new DateTimeOffset(maintenant.AddMinutes(-5)).ToUnixTimeSeconds(),
            ["iat"] = new DateTimeOffset(maintenant).ToUnixTimeSeconds(),
            ["exp"] = new DateTimeOffset(expiration).ToUnixTimeSeconds(),
            ["context"] = contexte,
        };
        var entete = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }));
        var corps = B64(JsonSerializer.SerializeToUtf8Bytes(payload));
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var signature = B64(hmac.ComputeHash(Encoding.ASCII.GetBytes($"{entete}.{corps}")));
        return $"{entete}.{corps}.{signature}";
    }

    private static string B64(byte[] octets) => Base64UrlEncoder.Encode(octets);
}
