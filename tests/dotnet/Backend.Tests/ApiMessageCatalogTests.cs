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

        // ── Complétude : les domaines convertis n'ont plus de message hors catalogue ───────────────────────────────

        private static readonly string[] FichiersConvertis =
        {
            "Controllers/AuthController.cs", "Controllers/CartController.cs", "Controllers/OrdersController.cs", "Controllers/PaymentsController.cs",
            "Controllers/SimulatedPaymentsController.cs", "Controllers/WalletController.cs", "Controllers/WithdrawalsController.cs",
            "Controllers/SubscriptionsController.cs", "Controllers/PromoCodesController.cs", "Controllers/AdminRefundsController.cs",
            "Controllers/AdminWithdrawalsController.cs", "Controllers/AdminWalletController.cs", "Controllers/AdminOrdersController.cs",
            // Tutorat
            "Controllers/TutorProfileController.cs", "Controllers/TutorBookingController.cs", "Controllers/TutorReviewController.cs", "Controllers/TutorAssignmentController.cs",
            "Controllers/TutorInsightsController.cs", "Controllers/TutorSessionMaterialController.cs", "Controllers/TutorVerificationController.cs",
            "Controllers/AdminTutorVerificationController.cs", "Controllers/AdminTutorReviewsController.cs", "Controllers/AdminSupervisionController.cs", "Controllers/TutorEngagementController.cs",
            "Controllers/TutorPolicyController.cs", "Controllers/VisioController.cs",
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
