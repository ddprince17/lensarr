using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Tests;

internal sealed class SmtpTlsFixture : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(15));
    private readonly X509Certificate2 certificate;
    private readonly string security;
    private readonly ILogger<SmtpTlsFixture> logger;
    private readonly IExceptionDiagnostics diagnostics;
    internal int Port { get; }
    internal bool Submitted { get; private set; }
    internal bool FailQuitAfterAcceptance { get; init; }
    internal bool QuitReceived { get; private set; }
    internal string Message { get; private set; } = "";
    internal Exception? Failure { get; private set; }
    internal Task Completion { get; }

    internal SmtpTlsFixture(X509Certificate2 certificate, string security, ILogger<SmtpTlsFixture> logger, IExceptionDiagnostics diagnostics)
    {
        this.certificate = certificate;
        this.security = security;
        this.logger = logger;
        this.diagnostics = diagnostics;
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Completion = ServeAsync(lifetime.Token);
    }

    private async Task ServeAsync(CancellationToken ct)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            await using var network = client.GetStream();
            if (security == "starttls")
            {
                using var greetingReader = new StreamReader(network, Encoding.ASCII, false, 1024, true);
                await using var greetingWriter = Writer(network);
                await ReplyAsync(greetingWriter, "220 localhost SMTP fixture", ct);
                await ExpectAsync(greetingReader, "EHLO ", ct);
                await ReplyAsync(greetingWriter, "250-localhost", ct);
                await ReplyAsync(greetingWriter, "250 STARTTLS", ct);
                await ExpectAsync(greetingReader, "STARTTLS", ct);
                await ReplyAsync(greetingWriter, "220 Ready for TLS", ct);
            }
            await using var tls = new SslStream(network, true);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, ct);
            using var reader = new StreamReader(tls, Encoding.ASCII, false, 1024, true);
            await using var writer = Writer(tls);
            if (security == "ssl")
            {
                await ReplyAsync(writer, "220 localhost SMTP fixture", ct);
            }
            await ExpectAsync(reader, "EHLO ", ct);
            await ReplyAsync(writer, "250 localhost", ct);
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (line.StartsWith("MAIL FROM:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                {
                    await ReplyAsync(writer, "250 Accepted", ct);
                }
                else if (line == "DATA")
                {
                    await ReplyAsync(writer, "354 Send message", ct);
                    Message = await ExpectMessageAsync(reader, ct);
                    Submitted = true;
                    await ReplyAsync(writer, "250 Queued", ct);
                }
                else if (line == "QUIT")
                {
                    QuitReceived = true;
                    if (FailQuitAfterAcceptance)
                    {
                        await ReplyAsync(writer, "421 Synthetic disconnect after acceptance", ct);
                        return;
                    }
                    await ReplyAsync(writer, "221 Goodbye", ct);
                    return;
                }
                else
                {
                    throw new InvalidOperationException("Unexpected command in the local SMTP TLS fixture.");
                }
            }
        }
        catch (Exception exception) when (exception is IOException or System.Security.Authentication.AuthenticationException or OperationCanceledException or SocketException)
        {
            Failure = diagnostics.Sanitize(exception, new Connection());
            logger.LogDebug(Failure, "Local SMTP TLS fixture on port {Port} closed before completing the exchange.", Port);
        }
    }

    private static StreamWriter Writer(Stream stream) => new(stream, new UTF8Encoding(false), 1024, true)
    {
        NewLine = "\r\n",
        AutoFlush = true
    };

    private static Task ReplyAsync(StreamWriter writer, string response, CancellationToken ct) => writer.WriteLineAsync(response.AsMemory(), ct);

    private static async Task ExpectAsync(StreamReader reader, string prefix, CancellationToken ct)
    {
        var line = await reader.ReadLineAsync(ct) ?? throw new EndOfStreamException("SMTP client closed the local TLS fixture.");
        if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The local SMTP TLS fixture expected a " + prefix + " command.");
        }
    }

    private static async Task<string> ExpectMessageAsync(StreamReader reader, CancellationToken ct)
    {
        var message = new StringBuilder();
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line == ".")
            {
                return message.ToString();
            }
            message.AppendLine(line.StartsWith("..", StringComparison.Ordinal) ? line[1..] : line);
        }
        throw new EndOfStreamException("SMTP client closed the TLS fixture before completing the message.");
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        listener.Stop();
        await Completion;
        lifetime.Dispose();
    }
}
