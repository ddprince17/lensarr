using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.AI.OpenAI;

/// <summary>Shared typed Responses API transport; the owning typed client controls the HTTP lifetime.</summary>
internal sealed class OpenAiStructuredResponse(HttpClient client, ISecretProtector secrets)
{
    private readonly HttpClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private static readonly JsonSerializerOptions Options = new(ModelJson.Options)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    internal async Task<T> GenerateAsync<T>(AppSettings settings, string instructions, string input, string schemaName,
        object schema, int maximumOutputTokens, CancellationToken ct)
    {
        Validate(settings);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/responses");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secrets.Unprotect(settings.AiKeyCiphertext));
        request.Content = JsonContent.Create(new
        {
            model = settings.AiModel,
            store = false,
            max_output_tokens = maximumOutputTokens,
            instructions,
            input,
            text = new
            {
                format = new
                {
                    type = "json_schema",
                    name = schemaName,
                    strict = true,
                    schema
                }
            }
        }, options: ModelJson.Options);
        using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new ReportingException($"OpenAI returned HTTP {(int)response.StatusCode}. Verify the model, credential and account limits.", 502);
        }

        var result = await ReadAsync(response.Content, ct).ConfigureAwait(false);
        if (result.Status != "completed")
        {
            throw new ReportingException("OpenAI did not complete the proposal. No exception was saved.", 502);
        }

        foreach (var output in result.Output ?? [])
        {
            if (output is null)
            {
                throw new ReportingException("OpenAI returned invalid output. No exception was saved.", 502);
            }

            foreach (var part in output.Content ?? [])
            {
                if (part is null || part.Type == "refusal")
                {
                    throw new ReportingException("OpenAI declined or returned invalid content. No exception was saved.", 502);
                }

                if (part.Type == "output_text")
                {
                    return Deserialize<T>(part.Text);
                }
            }
        }
        throw new ReportingException("OpenAI returned no usable proposal. No exception was saved.", 502);
    }

    internal static void Validate(AppSettings settings)
    {
        if (!settings.AiEnabled || string.IsNullOrWhiteSpace(settings.AiModel) || string.IsNullOrWhiteSpace(settings.AiKeyCiphertext))
        {
            throw new ReportingException("Enable OpenAI and configure its model and API key in settings.");
        }
    }

    private static async Task<OpenAiResponse> ReadAsync(HttpContent content, CancellationToken ct)
    {
        try
        {
            return await content.ReadFromJsonAsync<OpenAiResponse>(Options, ct).ConfigureAwait(false) ??
                throw new ReportingException("OpenAI returned an empty response. No exception was saved.", 502);
        }
        catch (JsonException error)
        {
            throw new ReportingException("OpenAI returned an incompatible response. No exception was saved.", 502, error);
        }
    }

    private static T Deserialize<T>(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ReportingException("OpenAI returned an empty proposal. No exception was saved.", 502);
        }

        try
        {
            return JsonSerializer.Deserialize<T>(text, Options) ?? throw new ReportingException("OpenAI returned an empty proposal. No exception was saved.", 502);
        }
        catch (JsonException error)
        {
            throw new ReportingException("OpenAI returned an incompatible proposal. No exception was saved.", 502, error);
        }
    }
}
