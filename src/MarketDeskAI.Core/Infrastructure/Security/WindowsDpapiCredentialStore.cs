using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using MarketDeskAI.Services.Abstractions;

namespace MarketDeskAI.Core.Infrastructure.Security;

[SupportedOSPlatform("windows")]
public sealed class WindowsDpapiCredentialStore : ICredentialStore
{
    private static readonly byte[] OptionalEntropy = Encoding.UTF8.GetBytes("MarketDeskAI.CredentialStore.v1");
    private readonly string _directoryPath;

    public WindowsDpapiCredentialStore(string? directoryPath = null)
    {
        _directoryPath = directoryPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MarketDeskAI",
            "Credentials");
    }

    public async Task SaveAsync(string name, string secret, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);

        var path = GetPath(name);
        Directory.CreateDirectory(_directoryPath);
        var plaintext = Encoding.UTF8.GetBytes(secret);
        byte[]? protectedBytes = null;
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            protectedBytes = ProtectedData.Protect(plaintext, OptionalEntropy, DataProtectionScope.CurrentUser);
            await File.WriteAllBytesAsync(temporaryPath, protectedBytes, cancellationToken);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (protectedBytes is not null)
            {
                CryptographicOperations.ZeroMemory(protectedBytes);
            }

            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public async Task<string?> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var path = GetPath(name);
        if (!File.Exists(path))
        {
            return null;
        }

        var protectedBytes = await File.ReadAllBytesAsync(path, cancellationToken);
        byte[]? plaintext = null;
        try
        {
            plaintext = ProtectedData.Unprotect(protectedBytes, OptionalEntropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        File.Delete(GetPath(name));
        return Task.CompletedTask;
    }

    private string GetPath(string name)
    {
        var nameHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        return Path.Combine(_directoryPath, $"{nameHash}.secret");
    }
}
