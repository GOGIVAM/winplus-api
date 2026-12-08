using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backend.Services.Localization;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Refus de l'API : code stable et rédaction dans la langue de la requête (Services/Localization).
    /// Le dernier test relit le code source des domaines convertis et échoue si un message renvoyé au client
    /// n'est pas au catalogue : un nouveau refus ne peut plus partir en une seule langue sans qu'on le voie.
    /// </summary>
    public class ApiMessageCatalogTests
    {
        [Theory]
        [InlineData("Commande introuvable", "order.not_found", "Commande introuvable.", "Order not found.")]
        [InlineData("commande introuvable.", "order.not_found", "Commande introuvable.", "Order not found.")]
        [InlineData("Commande non trouvée", "order.not_found", "Commande introuvable.", "Order not found.")]
        [InlineData("Internal server error", "common.server_error", "Une erreur est survenue sur le serveur. Réessayez dans un instant.", "Something went wrong on the server. Try again in a moment.")]
        [InlineData("Invalid email or password", "auth.invalid_credentials", "E-mail ou mot de passe incorrect.", "Incorrect email or password.")]
        [InlineData("Too many failed attempts. Please request a new code.", "auth.code_too_many_attempts", "Trop de tentatives. Demandez un nouveau code.", "Too many attempts. Request a new code.")]
        // Le tutoiement d'un écran est voulu : la rédaction française d'origine reste telle quelle.
        [InlineData("  Trop de tentatives.   Demande un nouveau code. ", "auth.code_too_many_attempts", "Trop de tentatives. Demande un nouveau code.", "Too many attempts. Request a new code.")]
        [InlineData("Une autre opération sur ton solde est en cours. Réessaie dans un instant.", "wallet.concurrent_operation", "Une autre opération sur ton solde est en cours. Réessaie dans un instant.", "Another operation on your balance is in progress. Try again in a moment.")]
        public void Texte_connu_dans_une_langue_ou_l_autre_donne_le_meme_code_et_les_deux_redactions(string texte, string code, string fr, string en)
        {
            var m = ApiMessageCatalog.Find(texte);
            Assert.NotNull(m);
            Assert.Equal(code, m!.Code);
            Assert.Equal(fr, m.For("fr"));
            Assert.Equal(en, m.For("en"));
        }

        [Fact]
        public void Message_a_valeur_inseree_la_valeur_est_reportee_dans_les_deux_langues_casse_conservee()
        {
            var m = ApiMessageCatalog.Find("Le montant minimum de retrait est de 500 FCFA.");
            Assert.Equal("withdrawal.below_minimum", m!.Code);
            Assert.Equal("The minimum withdrawal amount is 500 FCFA.", m.En);

            var plan = ApiMessageCatalog.Find("Le plan Premium est réservé au public « Élèves ».");
            Assert.Equal("subscription.plan_audience", plan!.Code);
            Assert.Equal("The Premium plan is reserved for “Élèves” accounts.", plan.En);

            var promo = ApiMessageCatalog.Find("Promo code 'BAC2027' already exists");
            Assert.Equal("promo.already_exists", promo!.Code);
            Assert.Equal("Le code promo « BAC2027 » existe déjà.", promo.Fr);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Bonjour, peux-tu m'expliquer ce chapitre ?")]
        [InlineData("Message jamais déclaré au catalogue.")]
        public void Texte_inconnu_rien_n_est_trouve(string? texte) => Assert.Null(ApiMessageCatalog.Find(texte));

        [Fact]
        public void Corps_d_erreur_en_anglais_message_traduit_et_code_ajoute_les_autres_champs_intacts()
        {
            var body = new JsonObject { ["success"] = false, ["error"] = "Commande introuvable", ["orderId"] = 42 };
            Assert.True(ErrorMessageLocalizationFilter.Apply(body, "en"));
            Assert.Equal("Order not found.", (string?)body["error"]);
            Assert.Equal("order.not_found", (string?)body["code"]);
            Assert.False((bool)body["success"]!);
            Assert.Equal(42, (int)body["orderId"]!);
        }

        [Fact]
        public void Corps_d_erreur_en_francais_un_refus_ecrit_en_anglais_est_rendu_en_francais()
        {
            var body = new JsonObject { ["error"] = "Internal server error" };
            Assert.True(ErrorMessageLocalizationFilter.Apply(body, "fr"));
            Assert.Equal("Une erreur est survenue sur le serveur. Réessayez dans un instant.", (string?)body["error"]);
            Assert.Equal("common.server_error", (string?)body["code"]);
        }

        [Theory]
        [InlineData("code", "not_eligible")]
        [InlineData("errorCode", "TWO_FACTOR_INVALID")]
        [InlineData("Code", "below_minimum")]
        public void Un_code_deja_present_n_est_jamais_modifie_ni_double(string champ, string valeur)
        {
            // Le site et le mobile prennent des décisions sur ces codes : le filtre traduit le texte, rien d'autre.
            var body = new JsonObject { ["error"] = "Code incorrect.", [champ] = valeur };
            ErrorMessageLocalizationFilter.Apply(body, "en");
            Assert.Equal("Incorrect code.", (string?)body["error"]);
            Assert.Equal(valeur, (string?)body[champ]);
            Assert.Equal(2, body.Count);
        }

        [Fact]
        public void Message_inconnu_ou_champ_non_textuel_le_corps_reste_identique()
        {
            var body = new JsonObject { ["error"] = "Message jamais déclaré au catalogue.", ["message"] = 12, ["detail"] = "Commande introuvable" };
            var avant = body.ToJsonString();
            Assert.False(ErrorMessageLocalizationFilter.Apply(body, "en"));
            Assert.Equal(avant, body.ToJsonString());
        }

        [Fact]
        public void Aucune_redaction_du_catalogue_ne_porte_de_detail_interne()
        {
            // Pas de trace, de requête, de chemin ni de nom technique dans ce qui part au client.
            var interdit = new Regex(@"(?i)\b(select|insert|update|delete)\s+.+\b(from|into|set)\b|stack ?trace|exception|\.cs\b|[A-Z]:\\|/src/|npgsql|postgres");
            foreach (var code in CodesDeclares())
            {
                var m = ApiMessageCatalog.ByCodeOrNull(code)!;
                Assert.False(interdit.IsMatch(m.Fr), $"{code} (fr) : {m.Fr}");
                Assert.False(interdit.IsMatch(m.En), $"{code} (en) : {m.En}");
                Assert.False(string.IsNullOrWhiteSpace(m.Fr) || string.IsNullOrWhiteSpace(m.En), code);
            }
        }

        [Theory]
        [InlineData("Formation introuvable", "course.not_found", "Course not found.")]
        [InlineData("Quiz not found", "quiz.not_found", "Quiz not found.")]
        [InlineData("Quiz with id 42 not found", "quiz.id_not_found", "Quiz with id 42 not found.")]
        [InlineData("Votre plan permet 3 classe(s) active(s). Archivez une classe ou passez à un plan supérieur.", "class.plan_max_classes", "Your plan allows 3 active class(es). Archive a class or upgrade your plan.")]
        [InlineData("La note doit être comprise entre 0 et 20.", "homework.score_range", "The score must be between 0 and 20.")]
        [InlineData("Cannot unenroll: the 7-day unenroll window has passed", "enrollment.unenroll_window_passed", "Cannot unenroll: the 7-day unenroll window has passed.")]
        public void Formations_classes_devoirs_quiz_code_et_redaction_anglaise(string texte, string code, string en)
        {
            var m = ApiMessageCatalog.Find(texte);
            Assert.NotNull(m);
            Assert.Equal(code, m!.Code);
            Assert.Equal(en, m.En);
        }

        [Fact]
        public void Devoirs_et_quiz_le_tutoiement_d_origine_reste_en_francais()
        {
            Assert.Equal("Tu as déjà soumis ce devoir.", ApiMessageCatalog.Find("Tu as déjà soumis ce devoir.")!.Fr);
            Assert.Equal("Tu ne peux supprimer que tes propres tentatives.", ApiMessageCatalog.Find("Tu ne peux supprimer que tes propres tentatives.")!.Fr);
        }

        [Fact]
        public void Ajout_d_un_eleve_le_refus_sur_l_adresse_garde_son_propre_code_et_son_texte()
        {
            // Demande de la sécurité : ce refus ne doit être rapproché d'aucun autre.
            var m = ApiMessageCatalog.Find("Aucun compte WinPlus avec cet email.")!;
            Assert.Equal("class.no_account_with_email", m.Code);
            Assert.Equal("Aucun compte WinPlus avec cet email.", m.Fr);
        }

        // ── Complétude : les domaines convertis n'ont plus de message hors catalogue ───────────────────────────────

        private static readonly string[] FichiersConvertis =
        {
            "Controllers/AuthController.cs", "Controllers/CartController.cs", "Controllers/InstitutionReportCardsController.cs", "Controllers/InstitutionClassRolesController.cs", "Controllers/OrdersController.cs", "Controllers/PaymentsController.cs",
            "Controllers/SimulatedPaymentsController.cs", "Controllers/WalletController.cs", "Controllers/WithdrawalsController.cs",
            "Controllers/SubscriptionsController.cs", "Controllers/PromoCodesController.cs", "Controllers/AdminRefundsController.cs",
            "Controllers/AdminWithdrawalsController.cs", "Controllers/AdminWalletController.cs", "Controllers/AdminOrdersController.cs",
            // Tutorat
            "Controllers/TutorProfileController.cs", "Controllers/TutorBookingController.cs", "Controllers/TutorReviewController.cs", "Controllers/TutorAssignmentController.cs",
            "Controllers/TutorInsightsController.cs", "Controllers/TutorSessionMaterialController.cs", "Controllers/TutorVerificationController.cs",
            "Controllers/AdminTutorVerificationController.cs", "Controllers/AdminTutorReviewsController.cs", "Controllers/AdminSupervisionController.cs", "Controllers/TutorEngagementController.cs",
            "Controllers/TutorPolicyController.cs", "Controllers/VisioController.cs",
            // Formations, classes, devoirs, quiz
            "Controllers/TeacherCourseController.cs", "Controllers/AdminCourseController.cs", "Controllers/CourseCatalogController.cs", "Controllers/CourseCertificateController.cs",
            "Controllers/CourseChannelController.cs", "Controllers/CourseEnrollmentController.cs", "Controllers/CoursePlayerController.cs", "Controllers/EnrollmentsController.cs",
            "Controllers/AssignmentsController.cs", "Controllers/ClassLogbookController.cs", "Controllers/ClassTimetableController.cs", "Controllers/TeacherClassesController.cs",
            "Controllers/TeacherStudentLinksController.cs", "Controllers/TeacherContentController.cs", "Controllers/TeacherController.cs", "Controllers/QuizzesController.cs",
            "Controllers/QuizMistakesController.cs",
            // WinAI, compte, messagerie, groupes, forum, parent, établissement, administration
            "Controllers/AIController.cs", "Controllers/AcademicRecordsController.cs", "Controllers/AdminAffiliateController.cs", "Controllers/AdminAlbumsController.cs",
            "Controllers/AdminCatalogController.cs", "Controllers/AdminConcoursEventsController.cs", "Controllers/AdminController.cs", "Controllers/AdminExamsController.cs",
            "Controllers/AdminInstitutionWalletController.cs", "Controllers/AdminLibraryController.cs", "Controllers/AdminPlansController.cs", "Controllers/AdminTranslationsController.cs",
            "Controllers/AdminUploadsController.cs", "Controllers/AdminUsersController.cs", "Controllers/AiAliasController.cs", "Controllers/AnalyticsController.cs",
            "Controllers/AnnouncementController.cs", "Controllers/CategoriesController.cs", "Controllers/ChatbotController.cs", "Controllers/ContactController.cs",
            "Controllers/ContentTranslationsController.cs", "Controllers/CoverController.cs", "Controllers/CurriculumController.cs", "Controllers/ExamCoachController.cs",
            "Controllers/ExamStatsController.cs", "Controllers/FavoriteCollectionsController.cs", "Controllers/FavoritesController.cs", "Controllers/FocusSessionController.cs",
            "Controllers/ForumController.cs", "Controllers/GoalsController.cs", "Controllers/GroupsController.cs", "Controllers/HistoryController.cs",
            "Controllers/InstitutionAnnouncementsController.cs", "Controllers/InstitutionBulletinsController.cs", "Controllers/InstitutionController.cs", "Controllers/InstitutionHomeworkController.cs",
            "Controllers/InstitutionLicenseController.cs", "Controllers/InstitutionMobileController.cs", "Controllers/InstitutionMockExamsController.cs", "Controllers/InstitutionMonthlyReportController.cs",
            "Controllers/InstitutionNetworkController.cs", "Controllers/InstitutionOnboardingController.cs", "Controllers/InstitutionStudentsController.cs", "Controllers/InstitutionTeachersController.cs",
            "Controllers/LibraryController.cs", "Controllers/MarketingController.cs", "Controllers/MessagesController.cs", "Controllers/NotificationsController.cs",
            "Controllers/ParentAlertController.cs", "Controllers/ParentController.cs", "Controllers/ParentCreditsController.cs", "Controllers/ParentReportController.cs",
            "Controllers/ParentTeacherMeetingsController.cs", "Controllers/PricingController.cs", "Controllers/ProfileMediaController.cs", "Controllers/ReviewsController.cs",
            "Controllers/RevisionNotesController.cs", "Controllers/RevisionsController.cs", "Controllers/SessionsController.cs", "Controllers/StudentController.cs",
            "Controllers/StudentReportsController.cs", "Controllers/StudyGroupsController.cs", "Controllers/SubjectsController.cs", "Controllers/TestimonialsController.cs",
            "Controllers/UsersController.cs", "Controllers/WeeklyGoalController.cs", "Controllers/WinAiSourcesController.cs",
        };

        private static string RacineDotnet()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var candidat = Path.Combine(dir.FullName, "dotnet", "Controllers");
                if (Directory.Exists(candidat)) return Path.Combine(dir.FullName, "dotnet");
            }
            throw new DirectoryNotFoundException("dossier dotnet/ introuvable depuis " + AppContext.BaseDirectory);
        }

        private static IEnumerable<string> CodesDeclares()
        {
            var racine = Path.Combine(RacineDotnet(), "Services", "Localization");
            var re = new Regex(@"Add(?:Pattern)?\(""([a-z0-9_.]+)""");
            return Directory.GetFiles(racine, "ApiMessageCatalog.*.cs").SelectMany(f => re.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).Distinct();
        }

        [Fact]
        public void Chaque_code_est_unique_en_minuscules_pointees_et_retrouvable()
        {
            var racine = Path.Combine(RacineDotnet(), "Services", "Localization");
            var re = new Regex(@"Add(?:Pattern)?\(""([^""]+)""");
            var codes = Directory.GetFiles(racine, "ApiMessageCatalog.*.cs").SelectMany(f => re.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).ToList();
            Assert.True(codes.Count >= 140, $"catalogue trop court : {codes.Count}");
            Assert.Empty(codes.GroupBy(c => c).Where(g => g.Count() > 1).Select(g => g.Key));
            Assert.All(codes, c => Assert.Matches("^[a-z0-9]+(\\.[a-z0-9_]+)+$", c));
            Assert.All(codes, c => Assert.NotNull(ApiMessageCatalog.ByCodeOrNull(c)));
        }

        [Fact]
        public void Domaines_convertis_tout_message_d_erreur_ecrit_en_dur_figure_au_catalogue()
        {
            var racine = RacineDotnet();
            // error = "..." ou message = "..." dans un corps de réponse (chaînes simples ; les chaînes à valeur insérée
            // sont vérifiées par leurs gabarits dans le test des valeurs insérées).
            var re = new Regex(@"\b(?:error|message)\s*=\s*""((?:[^""\\]|\\.)+)""");
            var manquants = new List<string>();
            foreach (var rel in FichiersConvertis)
            {
                var chemin = Path.Combine(racine, rel.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(chemin), "contrôleur déclaré converti mais introuvable : " + rel);
                foreach (var ligne in File.ReadLines(chemin))
                {
                    if (ligne.Contains("_logger")) continue;
                    foreach (Match m in re.Matches(ligne))
                    {
                        var texte = Regex.Unescape(m.Groups[1].Value);
                        if (texte.Length < 4 || !texte.Contains(' ')) continue;   // codes techniques (« too_many_requests »)
                        if (ApiMessageCatalog.Find(texte) == null) manquants.Add($"{Path.GetFileName(rel)} : {texte}");
                    }
                }
            }
            Assert.True(manquants.Count == 0, "Messages renvoyés au client sans entrée au catalogue (Services/Localization) :\n" + string.Join("\n", manquants.Distinct()));
        }
    }
}
