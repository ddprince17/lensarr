using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace DavidHome.Lensarr.Notifications.Email;

/// <summary>Validates SMTP certificates when an administrator opts into trusting self-signed certificates.</summary>
public static class SmtpCertificateValidator
{
    /// <summary>Accepts valid certificates or a self-signed leaf whose only chain error is an untrusted root.</summary>
    /// <param name="certificate">The certificate presented by the SMTP server.</param>
    /// <param name="chain">The certificate chain evaluated by the TLS implementation.</param>
    /// <param name="errors">The TLS implementation's certificate, hostname and chain validation results.</param>
    /// <returns>Whether the certificate is acceptable without relaxing hostname, date or other validation checks.</returns>
    public static bool Validate(X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            return false;
        }
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }
        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || chain is null || chain.ChainElements.Count != 1)
        {
            return false;
        }
        var leaf = chain.ChainElements[0].Certificate;
        var now = DateTime.UtcNow;
        if (!certificate.GetRawCertData().AsSpan().SequenceEqual(leaf.RawData) ||
            !leaf.SubjectName.RawData.AsSpan().SequenceEqual(leaf.IssuerName.RawData) ||
            now < leaf.NotBefore.ToUniversalTime() || now > leaf.NotAfter.ToUniversalTime())
        {
            return false;
        }
        return chain.ChainStatus.Any(status => status.Status == X509ChainStatusFlags.UntrustedRoot) &&
            chain.ChainStatus.All(status => status.Status is X509ChainStatusFlags.NoError or X509ChainStatusFlags.UntrustedRoot);
    }
}
