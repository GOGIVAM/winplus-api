using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Recommandation de répétiteurs par WinAI (30/11/2026) : détection de la demande, critères tirés du message et du
    /// profil (matière citée ou point faible, classe, ville, mode, budget), parent pour son enfant lié, répétiteurs déjà
    /// attribués exclus, assouplissement classe puis ville puis matière, jamais le budget.
    /// </summary>
    public class TutorRecommendationTests
    {
        private const int Student = 801, Parent = 802, Child1 = 803, Child2 = 804, Teacher = 805, TutorA = 811, TutorB = 812;

        private sealed record Call(string? Subject, string? Level, decimal? MaxRate, string? Mode, string? City);

        private static (TutorRecommendationService Svc, List<Call> Calls, TestApplicationDbContext Db) Build(
            Func<Call, List<TutorSearchResultDto>>? results = null, Action<TestApplicationDbContext>? seed = null)
        {
            var db = TestApplicationDbContext.Create();
            User U(int id, string role, string first, string? city = null, string? level = null) =>
                new() { Id = id, Email = $"u{id}@it.local", Role = role, IsActive = true, FirstName = first, LastName = "IT", City = city, Level = level };
            db.Users.AddRange(U(Student, "student", "Ines", "Douala", "Terminale"), U(Parent, "parent", "Paul", "Yaoundé"),
                U(Child1, "student", "Marie", "Bafoussam", "Seconde"), U(Child2, "student", "Jean", null, "3ème"),
                U(Teacher, "teacher", "Tom"), U(TutorA, "teacher", "Awa"), U(TutorB, "teacher", "Bob"));
            db.ParentStudentLinks.Add(new ParentStudentLink { ParentId = Parent, StudentId = Child1, Status = "accepted" });
            seed?.Invoke(db);
            db.SaveChanges();

            var calls = new List<Call>();
            var tutors = new Mock<ITutorProfileService>();
            tutors.Setup(t => t.SearchAsync(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<decimal?>(), It.IsAny<bool>(), It.IsAny<int>(),
                    It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<double?>(), It.IsAny<string?>(),
                    It.IsAny<string?>(), It.IsAny<bool>()))
                .ReturnsAsync((string? subject, string? level, decimal? max, bool _, int _, int _, string? mode, string? city, bool _, double? _, string? _, string? _, bool _) =>
                {
                    var c = new Call(subject, level, max, mode, city);
                    calls.Add(c);
                    return results?.Invoke(c) ?? new List<TutorSearchResultDto> { Dto(TutorA), Dto(TutorB) };
                });
            return (new TutorRecommendationService(db, tutors.Object, NullLogger<TutorRecommendationService>.Instance), calls, db);
        }

        private static TutorSearchResultDto Dto(int id) => new()
        {
            UserId = id, FullName = $"Tuteur {id}", Title = new string('t', 200), FromHourlyRateXaf = 3000, AverageRating = 4.66,
            ReviewCount = 3, Subjects = new() { "Mathématiques" }, Levels = new() { "Terminale" }, OffersOnline = true,
        };

        [Theory]
        [InlineData("Je cherche un répétiteur en maths", true)]
        [InlineData("tu peux me trouver des cours particuliers ?", true)]
        [InlineData("Il me faut un prof à domicile pour mon fils", true)]
        [InlineData("I need a private tutor for physics", true)]
        [InlineData("soutien scolaire en anglais", true)]
        [InlineData("Explique-moi le théorème de Pythagore", false)]
        [InlineData("Quel cours suivre en maths ?", false)]
        [InlineData("", false)]
        public void Detecte_une_demande_de_repetiteur(string message, bool attendu)
        {
            var (svc, _, _) = Build();
            Assert.Equal(attendu, svc.IsTutorRequest(message));
        }

        [Theory]
        [InlineData("répétiteur en maths", "Mathématiques")]
        [InlineData("cours particuliers de Physique-Chimie", "Physique")]
        [InlineData("tutor for english", "Anglais")]
        [InlineData("un répétiteur en Histoire-Géographie", "Histoire-Géo")]
        [InlineData("un répétiteur svp", null)]
        public void Matiere_citee(string message, string? attendue) =>
            Assert.Equal(attendue, TutorRecommendationService.SubjectFromMessage(message));

        [Theory]
        [InlineData("répétiteur à 3000 F de l'heure max", 3000)]
        [InlineData("budget 5 000 FCFA", 5000)]
        [InlineData("répétiteur pas cher", null)]
        [InlineData("répétiteur pour 2 enfants", null)]
        public void Budget_du_message(string message, int? attendu) =>
            Assert.Equal(attendu.HasValue ? attendu.Value : (decimal?)null, TutorRecommendationService.BudgetFromMessage(message));

        [Fact]
        public async Task Eleve_matiere_citee_classe_ville_budget_et_cartes()
        {
            var (svc, calls, _) = Build();
            var rec = await svc.RecommendAsync(Student, "Je cherche un répétiteur en maths, 4000 F max");
            Assert.NotNull(rec);
            Assert.Equal("Mathématiques", rec!.Subject);
            Assert.Equal("message", rec.SubjectSource);
            Assert.Equal("Terminale", rec.Level);
            Assert.Equal("Douala", rec.City);
            Assert.Equal(4000, rec.MaxHourlyRateXaf);
            Assert.Equal(new Call("Mathématiques", "Terminale", 4000, null, "Douala"), calls.Single());
            Assert.Equal(new[] { TutorA, TutorB }, rec.Tutors.Select(t => t.UserId));
            Assert.Equal(80, rec.Tutors[0].Title!.Length);
            Assert.Equal(4.7, rec.Tutors[0].AverageRating);
            Assert.Equal("Mathématiques", rec.Tutors[0].Subject);
        }

        [Fact]
        public async Task Sans_matiere_citee_le_point_faible_de_l_eleve()
        {
            var (svc, calls, _) = Build(seed: db =>
            {
                db.QuizMistakes.AddRange(
                    new QuizMistake { Question = "q", UserId = Student, Subject = "Physique", IsResolved = false },
                    new QuizMistake { Question = "q", UserId = Student, Subject = "Physique", IsResolved = false },
                    new QuizMistake { Question = "q", UserId = Student, Subject = "Chimie", IsResolved = false },
                    new QuizMistake { Question = "q", UserId = Student, Subject = "Mathématiques", IsResolved = true });
            });
            var rec = await svc.RecommendAsync(Student, "trouve-moi un répétiteur");
            Assert.Equal("Physique", rec!.Subject);
            Assert.Equal("weak", rec.SubjectSource);
            Assert.Equal(new[] { "Physique", "Chimie" }, rec.WeakSubjects);
            Assert.Equal("Physique", calls[0].Subject);
        }

        [Fact]
        public async Task En_ligne_ou_a_domicile_selon_le_message()
        {
            var (svc, calls, _) = Build();
            await svc.RecommendAsync(Student, "un répétiteur en ligne en chimie");
            Assert.Equal("online", calls.Last().Mode);
            await svc.RecommendAsync(Student, "un répétiteur à domicile en chimie");
            Assert.Equal("in_person", calls.Last().Mode);
        }

        [Fact]
        public async Task Parent_pour_son_enfant_lie_unique()
        {
            var (svc, calls, _) = Build();
            var rec = await svc.RecommendAsync(Parent, "il faut un répétiteur de français pour ma fille");
            Assert.Equal(Child1, rec!.ForStudentUserId);
            Assert.Equal("Marie", rec.ForStudentFirstName);
            Assert.Equal("Bafoussam", calls.Single().City);
            Assert.Equal("Seconde", calls.Single().Level);
            Assert.DoesNotContain(rec.Tutors, t => t.UserId == Child1 || t.UserId == Parent);
        }

        [Fact]
        public async Task Parent_de_plusieurs_enfants_prend_l_enfant_nomme()
        {
            var (svc, calls, _) = Build(seed: db => db.ParentStudentLinks.Add(new ParentStudentLink { ParentId = Parent, StudentId = Child2, Status = "accepted" }));
            var rec = await svc.RecommendAsync(Parent, "Un répétiteur de maths pour Jean");
            Assert.Equal(Child2, rec!.ForStudentUserId);
            // Jean n'a pas de ville : celle du parent.
            Assert.Equal("Yaoundé", calls.Single().City);
            var sansNom = await svc.RecommendAsync(Parent, "Un répétiteur de maths");
            Assert.Null(sansNom!.ForStudentUserId);
            Assert.Null(calls.Last().Level);
        }

        [Fact]
        public async Task Professeur_ou_autre_role_pas_de_recommandation()
        {
            var (svc, calls, _) = Build();
            Assert.Null(await svc.RecommendAsync(Teacher, "un répétiteur de maths"));
            Assert.Empty(calls);
        }

        [Fact]
        public async Task Un_repetiteur_deja_attribue_n_est_pas_repropose()
        {
            var (svc, _, _) = Build(seed: db =>
            {
                var profile = new TutorProfile { UserId = TutorA };
                db.TutorProfiles.Add(profile);
                db.SaveChanges();
                var a = new TutorAssignment { TutorProfileId = profile.Id, AssignedByUserId = Parent, Status = TutorAssignmentStatuses.Active };
                db.TutorAssignments.Add(a);
                db.SaveChanges();
                db.TutorAssignmentBeneficiaries.Add(new TutorAssignmentBeneficiary { TutorAssignmentId = a.Id, StudentUserId = Student });
            });
            var rec = await svc.RecommendAsync(Student, "un répétiteur de maths");
            Assert.Equal(new[] { TutorB }, rec!.Tutors.Select(t => t.UserId));
        }

        [Fact]
        public async Task Assouplit_classe_puis_ville_puis_matiere_jamais_le_budget()
        {
            var (svc, calls, _) = Build(results: c => c.Subject == null ? new List<TutorSearchResultDto> { Dto(TutorB) } : new());
            var rec = await svc.RecommendAsync(Student, "répétiteur de philo à 2000 F");
            Assert.Equal(new[] { "level", "city", "subject" }, rec!.Relaxed);
            Assert.Equal(4, calls.Count);
            Assert.All(calls, c => Assert.Equal(2000, c.MaxRate));
            Assert.Equal(new[] { TutorB }, rec.Tutors.Select(t => t.UserId));
        }

        [Fact]
        public async Task Rien_meme_assoupli_liste_vide()
        {
            var (svc, _, _) = Build(results: _ => new());
            var rec = await svc.RecommendAsync(Student, "répétiteur de philo");
            Assert.Empty(rec!.Tutors);
        }

        [Fact]
        public void Ce_que_recoit_WinAI_reprend_criteres_et_cartes()
        {
            var r = new TutorRecommendation
            {
                Subject = "Mathématiques", SubjectSource = "weak", City = "Douala", MaxHourlyRateXaf = 3000, Relaxed = new() { "level" },
                Tutors = new() { new TutorRecommendationCard { UserId = 12, Name = "Awa", Subjects = new() { "Mathématiques" } } },
            };
            var json = System.Text.Json.JsonSerializer.Serialize(ChatbotController.TutorRequestForAi(r));
            Assert.Contains("\"subject_source\":\"weak\"", json);
            Assert.Contains("\"user_id\":12", json);
            Assert.Contains("\"relaxed\":[\"level\"]", json);
        }
    }
}
