using System.Net.Http;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.DTOs;
using Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 30/11 : POST /sessions/{id}/summarize ne lisait jamais {id} ; tout compte consommait l'aide
    /// WinAI avec un identifiant quelconque. La séance doit exister et appartenir au professeur, avant tout appel.
    /// </summary>
    public class SessionSummarizeAccessTests
    {
        [Fact]
        public async Task SeanceInconnueOuDUnAutre_404_SansAppelerWinAI()
        {
            var service = new Mock<ITeachingSessionService>();
            service.Setup(s => s.IsCreatedByAsync(7, 42)).ReturnsAsync(false);
            var http = new Mock<IHttpClientFactory>(MockBehavior.Strict); // tout appel à WinAI ferait échouer le test
            var ctl = new SessionsController(service.Object, http.Object)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("user_id", "7"), new Claim("role", "teacher") }, "test")),
                    },
                },
            };

            var res = await ctl.Summarize("42", new GenerateSessionSummaryRequestDto { TranscriptText = "texte" }, CancellationToken.None);

            Assert.IsType<NotFoundObjectResult>(res);
            http.VerifyNoOtherCalls();
        }
    }
}
