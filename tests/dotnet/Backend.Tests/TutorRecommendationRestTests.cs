using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.DTOs;
using SendMessageRequest = Backend.Models.DTOs.SendMessageRequest;
using Backend.Services;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Recommandation de tuteurs sur le chemin REST /chatbot/message (01/12/2026), comme sur /stream : la demande part
    /// dans user_context.tutor_request (consigne de WinAI côté Python) et les cartes sont enregistrées avec la réponse
    /// de WinAI (pièce jointe « tutors »), relues par le site et le mobile.
    /// </summary>
    public class TutorRecommendationRestTests
    {
        private static TutorRecommendation Rec(int tutors) => new()
        {
            Subject = "Mathématiques", SubjectSource = "message", City = "Douala",
            Tutors = Enumerable.Range(1, tutors).Select(i => new TutorRecommendationCard { UserId = i, Name = $"Tuteur {i}" }).ToList(),
        };

        private static SendMessageRequest Request(TutorRecommendation r, bool includeContext = true) => new()
        {
            Content = "Je cherche un tuteur de maths à Douala",
            IncludeContext = includeContext,
            ResolvedTutorRequest = ChatbotController.TutorRequestForAi(r),
            ResolvedTutorAttachments = ChatbotController.TutorAttachmentsForMessage(r),
        };

        [Fact]
        public void Piece_jointe_tutors_cinq_cartes_au_plus_et_rien_sans_tuteur()
        {
            Assert.Null(ChatbotController.TutorAttachmentsForMessage(Rec(0)));
            var a = Assert.Single(ChatbotController.TutorAttachmentsForMessage(Rec(7))!);
            Assert.Equal("tutors", a.Type);
            using var doc = JsonDocument.Parse(a.Data);
            Assert.Equal(5, doc.RootElement.GetArrayLength());
            Assert.Equal(1, doc.RootElement[0].GetProperty("user_id").GetInt32());
        }

        [Fact]
        public async Task La_demande_part_dans_user_context_et_les_cartes_sont_enregistrees_avec_la_reponse()
        {
            var h = ChatbotHarness.Build();
            var res = await h.Svc.SendMessageAsync(1, Request(Rec(2)));

            using var body = JsonDocument.Parse(h.Handler.LastBody!);
            var tr = body.RootElement.GetProperty("user_context").GetProperty("tutor_request");
            Assert.Equal("message", tr.GetProperty("subject_source").GetString());
            Assert.Equal(2, tr.GetProperty("tutors").GetArrayLength());
            Assert.Equal("Tuteur 1", tr.GetProperty("tutors")[0].GetProperty("name").GetString());

            var att = Assert.Single(res.AssistantMessage.Attachments!);
            Assert.Equal("tutors", att.Type);
            Assert.Contains("\"user_id\":2", att.Data);
            Assert.Null(h.Created[0].Attachments);
        }

        [Fact]
        public async Task Sans_demande_de_tuteur_rien_dans_le_contexte_ni_dans_la_reponse()
        {
            var h = ChatbotHarness.Build();
            var res = await h.Svc.SendMessageAsync(1, new SendMessageRequest { Content = "Explique les fractions" });
            Assert.DoesNotContain("tutor_request", h.Handler.LastBody);
            Assert.True(res.AssistantMessage.Attachments == null || res.AssistantMessage.Attachments.Count == 0);
        }

        [Fact]
        public async Task WinAI_en_echec_pas_de_cartes_sous_le_message_de_repli()
        {
            var h = ChatbotHarness.Build(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var res = await h.Svc.SendMessageAsync(1, Request(Rec(2)));
            Assert.False(res.AiServiceSucceeded);
            Assert.True(res.AssistantMessage.Attachments == null || res.AssistantMessage.Attachments.Count == 0);
        }

        [Fact]
        public async Task Sans_contexte_WinAI_ne_voit_pas_les_tuteurs_donc_pas_de_cartes()
        {
            var h = ChatbotHarness.Build();
            var res = await h.Svc.SendMessageAsync(1, Request(Rec(2), includeContext: false));
            Assert.DoesNotContain("tutor_request", h.Handler.LastBody);
            Assert.True(res.AssistantMessage.Attachments == null || res.AssistantMessage.Attachments.Count == 0);
        }
    }
}
