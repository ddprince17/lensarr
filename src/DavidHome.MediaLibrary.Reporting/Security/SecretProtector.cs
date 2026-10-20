using DavidHome.MediaLibrary.Reporting.Contracts;
using Microsoft.AspNetCore.DataProtection;

namespace DavidHome.MediaLibrary.Reporting.Security;

/// <summary>Protects persisted secrets with the application&apos;s ASP.NET Data Protection purpose.</summary>
/// <param name="provider">The persistent ASP.NET Data Protection provider.</param>
public sealed class SecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    private readonly IDataProtector protector = (provider ?? throw new ArgumentNullException(nameof(provider)))
        .CreateProtector("MediaLibraryReporting.ConnectionSecrets.v1");
    /// <summary>Encrypts a credential using the persistent application key ring.</summary>
    /// <param name="secret">The plaintext credential to protect; an empty value remains empty.</param>
    /// <returns>Encrypts a credential using the persistent application key ring.</returns>
    public string Protect(string secret) => secret.Length == 0 ? "" : protector.Protect(secret);
    /// <summary>Decrypts a stored credential using the persistent application key ring.</summary>
    /// <param name="ciphertext">The protected credential to decrypt with the persistent key ring.</param>
    /// <returns>Decrypts a stored credential using the persistent application key ring.</returns>
    public string Unprotect(string ciphertext) => ciphertext.Length == 0 ? "" : protector.Unprotect(ciphertext);
}
