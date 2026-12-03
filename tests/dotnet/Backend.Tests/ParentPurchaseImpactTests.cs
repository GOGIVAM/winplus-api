using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// « Impact des achats » d'un parent (GET parent/credits/purchases/{enfant}/impact) : pour chaque contenu acheté
    /// pour l'enfant ces 30 derniers jours, la première consultation de l'enfant APRÈS l'achat. Les consultations sont
    /// désormais lues en une requête pour toute la liste (avant : une par achat) : ce test fige le résultat attendu.
    /// </summary>
    public class ParentPurchaseImpactTests
    {
        private const int Parent = 501, Enfant = 502, Autre = 503;

        [Fact]
        public async Task Premiere_consultation_apres_chaque_achat_et_contenus_jamais_ouverts()
        {
            using var db = TestApplicationDbContext.Create();
            var now = DateTime.UtcNow;
            db.Users.AddRange(
                new User { Id = Parent, Email = "p@impact.local", Role = "parent" },
                new User { Id = Enfant, Email = "e@impact.local", Role = "student" },
                new User { Id = Autre, Email = "o@impact.local", Role = "student" });
            db.ParentStudentLinks.Add(new ParentStudentLink { ParentId = Parent, StudentId = Enfant, Status = "accepted", InitiatedBy = Parent });
            db.Subjects.AddRange(
                new Subject { Id = 61, Title = "Maths BAC C" },
                new Subject { Id = 62, Title = "Physique" },
                new Subject { Id = 63, Title = "SVT" });

            // Trois achats pour l'enfant dans la fenêtre (entre 30 jours et 1 jour avant maintenant).
            void Achat(int orderId, int subjectId, DateTime date)
            {
                db.Orders.Add(new Order { Id = orderId, UserId = Parent, OrderNumber = $"CMD-{orderId}", Status = "Completed", CreatedAt = date });
                db.OrderItems.Add(new OrderItem { OrderId = orderId, SubjectId = subjectId, PriceAtPurchase = 500 });
                db.ParentCreditLedgers.Add(new ParentCreditLedger
                {
                    ParentId = Parent, ChildId = Enfant, OrderId = orderId, EntryType = "consumption", Amount = -500, PeriodStart = date,
                });
            }
            var achatMaths = now.AddDays(-10);
            var achatPhysique = now.AddDays(-5);
            var achatSvt = now.AddDays(-3);
            Achat(71, 61, achatMaths);
            Achat(72, 62, achatPhysique);
            Achat(73, 63, achatSvt);

            db.DownloadHistories.AddRange(
                new DownloadHistory { UserId = Enfant, SubjectId = 61, CreatedAt = achatMaths.AddDays(-2) },  // avant l'achat : ignorée
                new DownloadHistory { UserId = Enfant, SubjectId = 61, CreatedAt = achatMaths.AddDays(3) },   // la plus tardive
                new DownloadHistory { UserId = Enfant, SubjectId = 61, CreatedAt = achatMaths.AddDays(1) },   // la première après l'achat
                new DownloadHistory { UserId = Autre, SubjectId = 62, CreatedAt = achatPhysique.AddDays(1) }, // un autre élève
                new DownloadHistory { UserId = Enfant, SubjectId = 63, CreatedAt = achatSvt.AddHours(2) });
            await db.SaveChangesAsync();

            var ctl = new ParentCreditsController(db, NullLogger<ParentCreditsController>.Instance,
                new Mock<INtfyService>().Object, new Mock<IWalletService>().Object,
                new Mock<Backend.Services.Entitlements.IEntitlementService>().Object);
            var http = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("user_id", Parent.ToString()), new Claim(ClaimTypes.Role, "parent") }, "test")),
            };
            ctl.ControllerContext = new ControllerContext { HttpContext = http };

            var res = Assert.IsType<OkObjectResult>(await ctl.GetPurchaseImpact(Enfant.ToString()));
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(res.Value));
            var lignes = doc.RootElement.GetProperty("data").EnumerateArray()
                .ToDictionary(l => l.GetProperty("contentId").GetInt32());

            Assert.Equal(3, lignes.Count);
            Assert.True(lignes[61].GetProperty("consulted").GetBoolean());
            Assert.Equal(achatMaths.AddDays(1), lignes[61].GetProperty("firstConsultedAt").GetDateTime(), TimeSpan.FromSeconds(1));
            Assert.False(lignes[62].GetProperty("consulted").GetBoolean());
            Assert.Equal(JsonValueKind.Null, lignes[62].GetProperty("firstConsultedAt").ValueKind);
            Assert.Equal(achatSvt.AddHours(2), lignes[63].GetProperty("firstConsultedAt").GetDateTime(), TimeSpan.FromSeconds(1));
        }
    }
}
