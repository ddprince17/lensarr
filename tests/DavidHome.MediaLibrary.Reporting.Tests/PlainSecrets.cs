using DavidHome.MediaLibrary.Reporting.Contracts;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class PlainSecrets : ISecretProtector
{
    public string Protect(string secret) => secret;
    public string Unprotect(string ciphertext) => ciphertext;
}
