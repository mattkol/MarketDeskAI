using System.Text;
using MarketDeskAI.Core.Infrastructure.Security;

namespace MarketDeskAI.Tests;

public sealed class WindowsDpapiCredentialStoreTests
{
    [Fact]
    public async Task SaveGetAndDelete_ProtectsCredentialWithCurrentUserDpapi()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"MarketDeskAI-{Guid.NewGuid():N}");
        const string credentialName = "synthetic-test-credential";
        const string secret = "sample-only-not-a-real-api-key";

        try
        {
            var store = new WindowsDpapiCredentialStore(directory);

            await store.SaveAsync(credentialName, secret);
            var storedFiles = Directory.GetFiles(directory, "*.secret");
            Assert.Single(storedFiles);

            var ciphertext = await File.ReadAllBytesAsync(storedFiles[0]);
            Assert.DoesNotContain(secret, Encoding.UTF8.GetString(ciphertext), StringComparison.Ordinal);
            Assert.Equal(secret, await store.GetAsync(credentialName));

            await store.DeleteAsync(credentialName);
            Assert.Null(await store.GetAsync(credentialName));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
