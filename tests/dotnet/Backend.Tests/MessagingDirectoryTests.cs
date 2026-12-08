using Backend.Controllers;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Annuaire de la messagerie (07/12/2026) : qui peut écrire le premier à une personne qui
    /// n'est pas un contact lié.
    /// </summary>
    public class MessagingDirectoryTests
    {
        [Theory]
        [InlineData("student", "teacher")]
        [InlineData("parent", "teacher")]
        [InlineData("teacher", "teacher")]
        [InlineData("institution", "teacher")]
        [InlineData("student", "student")]
        public void AllowedFirstMessages(string from, string to)
        {
            Assert.True(MessagesController.OpenDirectoryAllows(from, to));
        }

        [Theory]
        // Un adulte n'écrit jamais le premier à un élève qui ne lui est pas lié.
        [InlineData("teacher", "student")]
        [InlineData("parent", "student")]
        [InlineData("institution", "student")]
        [InlineData("student", "parent")]
        [InlineData("student", "institution")]
        [InlineData("student", "admin")]
        [InlineData("admin", "student")]
        [InlineData(null, "teacher")]
        public void RefusedFirstMessages(string? from, string to)
        {
            Assert.False(MessagesController.OpenDirectoryAllows(from, to));
        }
    }
}
