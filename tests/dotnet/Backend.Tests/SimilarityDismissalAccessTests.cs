using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 30/11 : un professeur écartait la similarité entre les copies d'un autre professeur.
    /// </summary>
    public class SimilarityDismissalAccessTests
    {
        private const int ProfA = 1, ProfB = 2;

        private static TestApplicationDbContext Seed()
        {
            var db = TestApplicationDbContext.Create($"simdis-{Guid.NewGuid()}");
            db.Assignments.AddRange(
                new Assignment { Id = 1, TeacherId = ProfA, TeacherClassId = 1, Title = "Devoir A" },
                new Assignment { Id = 2, TeacherId = ProfB, TeacherClassId = 2, Title = "Devoir B" });
            db.Submissions.AddRange(
                new Submission { Id = 10, AssignmentId = 1, StudentId = 100 },
                new Submission { Id = 11, AssignmentId = 1, StudentId = 101 },
                new Submission { Id = 20, AssignmentId = 2, StudentId = 102 });
            db.SaveChanges();
            return db;
        }

        private static AssignmentService Service(TestApplicationDbContext db) =>
            new(db, NullLogger<AssignmentService>.Instance, Mock.Of<INtfyService>());

        [Fact]
        public async Task LeProfesseurDuDevoir_EcarteLaSimilarite()
        {
            using var db = Seed();
            await Service(db).DismissSimilarityAsync(ProfA, 11, 10);
            Assert.Single(db.SubmissionSimilarityDismissals);
        }

        [Theory]
        [InlineData(ProfB, 10, 11)] // copies d'un autre professeur
        [InlineData(ProfA, 10, 20)] // une copie hors de ses devoirs
        [InlineData(ProfA, 10, 999)] // copie inexistante
        [InlineData(ProfA, 10, 10)] // la même copie
        public async Task HorsDeSesDevoirs_EstRefuse(int teacher, int a, int b)
        {
            using var db = Seed();
            await Assert.ThrowsAsync<KeyNotFoundException>(() => Service(db).DismissSimilarityAsync(teacher, a, b));
            Assert.Empty(db.SubmissionSimilarityDismissals);
        }
    }
}
