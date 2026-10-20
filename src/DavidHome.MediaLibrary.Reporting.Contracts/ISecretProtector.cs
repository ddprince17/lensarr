using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Contracts;

/// <summary>Encryption and decryption of stored credentials using the persistent application key ring.</summary>
public interface ISecretProtector
{
    /// <summary>Encrypts a nonempty plaintext credential using the persistent application key ring.</summary>
    /// <param name="secret">The plaintext credential to protect; an empty value remains empty.</param>
    /// <returns>Protected credential text, or an empty string for an empty credential.</returns>
    string Protect(string secret);
    /// <summary>Decrypts a credential using the persistent key ring; missing keys are an error.</summary>
    /// <param name="ciphertext">The protected credential to decrypt with the persistent key ring.</param>
    /// <returns>The original plaintext credential, or an empty string for an empty value.</returns>
    string Unprotect(string ciphertext);
}
