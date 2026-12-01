using System;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Services.TempsReel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Plan UUID, lot 4a (messagerie et groupes) : un message, une conversation (par le compte de l'interlocuteur)
    /// ou un groupe d'étude désignés par leur uuid suivent exactement le même chemin que l'entier, contrôles compris.
    /// </summary>
    public class PublicIdMessagingTests
    {
        private const int Moi = 1, Autre = 2, Tiers = 3;

        private static TestApplicationDbContext Seed()
        {
            var db = TestApplicationDbContext.Create($"pidmsg-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = Moi, Email = "m@t.l", FirstName = "M", LastName = "M", PasswordHash = "x", Role = "student" },
                new User { Id = Autre, Email = "a@t.l", FirstName = "A", LastName = "A", PasswordHash = "x", Role = "student" },
                new User { Id = Tiers, Email = "t@t.l", FirstName = "T", LastName = "T", PasswordHash = "x", Role = "student" });
            db.DirectMessages.AddRange(
                new DirectMessage { Id = 10, FromUserId = Moi, ToUserId = Autre, Content = "a moi" },
                new DirectMessage { Id = 11, FromUserId = Autre, ToUserId = Tiers, Content = "pas a moi" });
            db.StudyGroups.Add(new StudyGroup { Id = 20, OwnerId = Autre, Name = "Revisions", JoinCode = "ABC123" });
            db.SaveChanges();
            return db;
        }

        private static ControllerContext As(ApplicationDbContext db, int userId) => new()
        {
            HttpContext = new DefaultHttpContext
            {
                RequestServices = new ServiceCollection().AddSingleton(db).BuildServiceProvider(),
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("user_id", userId.ToString()) }, "test")),
            },
        };

        private static MessagesController Messages(ApplicationDbContext db, int userId) => new(
            db, NullLogger<MessagesController>.Instance, new Mock<IHttpClientFactory>().Object, new Mock<IStorageService>().Object, new Mock<ITempsReel>().Object)
        { ControllerContext = As(db, userId) };

        private static StudyGroupsController StudyGroups(ApplicationDbContext db, int userId) =>
            new(db, NullLogger<StudyGroupsController>.Instance) { ControllerContext = As(db, userId) };

        private static int Status(IActionResult r) => r switch { ObjectResult o => o.StatusCode ?? 200, StatusCodeResult s => s.StatusCode, _ => 200 };

        [Fact]
        public async Task SupprimerSonMessage_ParUuid()
        {
            using var db = Seed();
            var uuid = db.DirectMessages.Single(m => m.Id == 10).PublicId.ToString();
            Assert.IsType<OkObjectResult>(await Messages(db, Moi).DeleteMessage(uuid));
            Assert.True(db.DirectMessages.Single(m => m.Id == 10).IsDeleted);
        }

        [Fact]
        public async Task MessageDAutrui_MemeRefusParUuidQueParEntier()
        {
            using var db = Seed();
            var parEntier = Status(await Messages(db, Moi).React("11", new ReactToMessageRequest("👍")));
            var parUuid = Status(await Messages(db, Moi).React(db.DirectMessages.Single(m => m.Id == 11).PublicId.ToString(), new ReactToMessageRequest("👍")));
            Assert.Equal(403, parEntier);
            Assert.Equal(parEntier, parUuid);
        }

        [Fact]
        public async Task Conversation_ParUuidDeLInterlocuteur()
        {
            using var db = Seed();
            var uuid = db.Users.Single(u => u.Id == Autre).PublicId.ToString();
            Assert.IsType<OkObjectResult>(await Messages(db, Moi).ArchiveConversation(uuid));
            Assert.Single(db.ArchivedConversations, a => a.UserId == Moi && a.OtherUserId == Autre);
        }

        [Fact]
        public async Task GroupeDEtude_NonMembre_MemeReponseParUuidQueParEntier()
        {
            using var db = Seed();
            var parEntier = Status(await StudyGroups(db, Moi).GetOne("20"));
            var parUuid = Status(await StudyGroups(db, Moi).GetOne(db.StudyGroups.Single().PublicId.ToString()));
            Assert.NotEqual(200, parEntier);
            Assert.Equal(parEntier, parUuid);
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
        public async Task ReferenceInvalideOuInconnue_404(string reference)
        {
            using var db = Seed();
            Assert.IsType<NotFoundResult>(await Messages(db, Moi).DeleteMessage(reference));
            Assert.IsType<NotFoundResult>(await Messages(db, Moi).ArchiveConversation(reference));
            Assert.IsType<NotFoundResult>(await StudyGroups(db, Moi).GetOne(reference));
            Assert.Empty(db.ArchivedConversations);
            Assert.DoesNotContain(db.DirectMessages, m => m.IsDeleted);
        }

        [Fact]
        public void MigrationSql_DoteLesCinqTables()
        {
            string? path = null;
            for (var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
            {
                var c = System.IO.Path.Combine(d.FullName, "dotnet", "Migrations", "SQL_PublicId_4a_Messagerie.sql");
                if (System.IO.File.Exists(c)) path = c;
            }
            Assert.NotNull(path);
            var sql = System.IO.File.ReadAllText(path!);
            foreach (var t in new[] { "DirectMessages", "MessageTemplates", "ChatGroups", "ChatGroupMessages", "StudyGroups" })
                Assert.Contains($"SELECT winplus_ensure_public_id('{t}');", sql);
        }
    }
}
