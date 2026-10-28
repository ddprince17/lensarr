using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DavidHome.Lensarr.Notifications.Email;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SmtpCertificateValidatorTests
{
    [TestMethod]
    public void AllowsSelfSignedLeafOnlyForAnUntrustedRootError()
    {
        using var certificate = SmtpTestCertificates.Create();
        using var chain = BuildChain(certificate);
        Assert.IsTrue(chain.ChainStatus.Any(status => status.Status == X509ChainStatusFlags.UntrustedRoot));
        Assert.IsTrue(SmtpCertificateValidator.Validate(certificate, chain, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.IsTrue(SmtpCertificateValidator.Validate(certificate, chain, SslPolicyErrors.None));
        Assert.IsFalse(SmtpCertificateValidator.Validate(certificate, chain, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.IsFalse(SmtpCertificateValidator.Validate(certificate, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.IsFalse(SmtpCertificateValidator.Validate(null, chain, SslPolicyErrors.RemoteCertificateNotAvailable));
    }

    [TestMethod]
    public void RejectsCertificatesThatAreNotValidForServerAuthentication()
    {
        using var certificate = SmtpTestCertificates.Create(serverAuthentication: false);
        using var chain = BuildChain(certificate);
        Assert.IsTrue(chain.ChainStatus.Any(status => status.Status.HasFlag(X509ChainStatusFlags.NotValidForUsage)));
        Assert.IsFalse(SmtpCertificateValidator.Validate(certificate, chain, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [TestMethod]
    public void RejectsNotYetValidCertificatesAndMismatchedChainEvidence()
    {
        using var future = SmtpTestCertificates.Create(notBefore: DateTimeOffset.UtcNow.AddDays(1));
        using var chain = BuildChain(future);
        Assert.IsFalse(SmtpCertificateValidator.Validate(future, chain, SslPolicyErrors.RemoteCertificateChainErrors));
        using var valid = SmtpTestCertificates.Create();
        using var validChain = BuildChain(valid);
        using var other = SmtpTestCertificates.Create();
        Assert.IsTrue(SmtpCertificateValidator.Validate(valid, validChain, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.IsFalse(SmtpCertificateValidator.Validate(other, validChain, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    private static X509Chain BuildChain(X509Certificate2 certificate)
    {
        var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        chain.Build(certificate);
        return chain;
    }
}
