using Backend.Services;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Pièces jointes (07/12/2026) : toutes les formes d'adresse du bucket sont reconnues pour être
    /// signées ; une adresse brute non signée donnait « AccessDenied » au destinataire.
    /// </summary>
    public class BucketKeyTests
    {
        private const string B = "winplus-files-mko";

        [Theory]
        [InlineData("https://winplus-files-mko.s3.eu-north-1.amazonaws.com/chat-attachments/5/a.pdf")]
        [InlineData("https://winplus-files-mko.s3.amazonaws.com/chat-attachments/5/a.pdf")]
        [InlineData("https://winplus-files-mko.s3-eu-north-1.amazonaws.com/chat-attachments/5/a.pdf")]
        [InlineData("https://s3.eu-north-1.amazonaws.com/winplus-files-mko/chat-attachments/5/a.pdf")]
        [InlineData("https://winplus-files-mko.s3.eu-north-1.amazonaws.com/chat-attachments/5/a.pdf?X-Amz-Expires=60")]
        public void BucketForms_GiveTheKey(string url)
        {
            Assert.Equal("chat-attachments/5/a.pdf", StorageService.TryGetBucketKey(url, B));
        }

        [Theory]
        [InlineData("https://autre-bucket.s3.eu-north-1.amazonaws.com/chat-attachments/5/a.pdf")]
        [InlineData("https://exemple.com/chat-attachments/5/a.pdf")]
        [InlineData("/uploads/chat-attachments/5/a.pdf")]
        public void OtherAddresses_AreLeftAlone(string url)
        {
            Assert.Null(StorageService.TryGetBucketKey(url, B));
        }

        [Fact]
        public void EncodedKey_IsDecoded()
        {
            Assert.Equal("chat-attachments/5/mon fichier.pdf",
                StorageService.TryGetBucketKey("https://winplus-files-mko.s3.amazonaws.com/chat-attachments/5/mon%20fichier.pdf", B));
        }
    }
}
