using DavidHome.Lensarr.Contracts;

namespace DavidHome.Lensarr.Tests;

internal sealed class PlainSecrets : ISecretProtector
{
    public string Protect(string secret) => secret;
    public string Unprotect(string ciphertext) => ciphertext;
}
