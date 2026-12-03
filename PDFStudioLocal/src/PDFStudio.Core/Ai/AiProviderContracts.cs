using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PDFStudio.Core.Ai;

public sealed record AiProviderSettings(
    bool Enabled = false,
    string ProviderKind = "Off",
    string EndpointUrl = "",
    string ModelName = "gpt-4o-mini",
    string? ApiKeyEnvVar = null,
    bool RequireExplicitApproval = true)
{
    public static IReadOnlyList<string> SupportedKinds { get; } =
    [
        "Off",
        "LocalHeuristic",
        "OpenAiCompatibleEndpoint"
    ];

    public static AiProviderSettings DisabledDefault { get; } = new();
}

public sealed record AiCompletionRequest(
    string TaskKind,
    string SystemPrompt,
    string UserPrompt);

public sealed record AiCompletionResponse(
    string Content,
    string ProviderId,
    string ModelUsed);

public interface IAiProvider
{
    string ProviderId { get; }
    bool IsEnabled { get; }
    Task<AiCompletionResponse> CompleteAsync(AiCompletionRequest request, CancellationToken ct = default);
}

/// <summary>
/// Persiste configurações do provedor de IA (sempre desativado por padrão).
/// </summary>
public sealed class AiProviderStore
{
    private readonly string _filePath;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public AiProviderStore(string? filePath = null)
    {
        _filePath = Path.GetFullPath(filePath ?? Path.Combine(AppPaths.LocalAppDataRoot, "ai-provider.json"));
    }

    public string FilePath => _filePath;

    public AiProviderSettings Load()
    {
        if (!File.Exists(_filePath))
            return AiProviderSettings.DisabledDefault;

        var json = File.ReadAllText(_filePath);
        if (string.IsNullOrWhiteSpace(json))
            return AiProviderSettings.DisabledDefault;

        var parsed = JsonSerializer.Deserialize<AiProviderSettings>(json) ?? AiProviderSettings.DisabledDefault;
        var normalizedKind = AiProviderSettings.SupportedKinds.Contains(parsed.ProviderKind) ? parsed.ProviderKind : "Off";
        bool effectiveEnabled = parsed.Enabled && !string.Equals(normalizedKind, "Off", StringComparison.Ordinal);
        return parsed with { Enabled = effectiveEnabled, ProviderKind = normalizedKind };
    }

    public void Save(AiProviderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var kind = AiProviderSettings.SupportedKinds.Contains(settings.ProviderKind) ? settings.ProviderKind : "Off";
        var normalized = settings with
        {
            Enabled = settings.Enabled && !string.Equals(kind, "Off", StringComparison.Ordinal),
            ProviderKind = kind,
            EndpointUrl = settings.EndpointUrl?.Trim() ?? "",
            ModelName = string.IsNullOrWhiteSpace(settings.ModelName) ? "local-default" : settings.ModelName.Trim(),
            ApiKeyEnvVar = string.IsNullOrWhiteSpace(settings.ApiKeyEnvVar) ? null : settings.ApiKeyEnvVar.Trim()
        };

        if (normalized.Enabled && normalized.ProviderKind == "OpenAiCompatibleEndpoint" &&
            (!Uri.TryCreate(normalized.EndpointUrl, UriKind.Absolute, out var uri) ||
             (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
        {
            throw new ArgumentException("Informe um endpoint http:// ou https:// válido para o provedor OpenAI-compatível.");
        }

        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var stage = _filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(stage, JsonSerializer.Serialize(normalized, JsonOptions));
            File.Move(stage, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }
}

public static partial class AiProviderFactory
{
    public static IAiProvider Create(AiProviderSettings? settings, HttpMessageHandler? httpHandler = null)
    {
        if (settings is null || !settings.Enabled || string.Equals(settings.ProviderKind, "Off", StringComparison.OrdinalIgnoreCase))
            return DisabledAiProvider.Instance;

        return settings.ProviderKind switch
        {
            "LocalHeuristic" => new LocalOfflineAiProvider(settings.ModelName),
            "OpenAiCompatibleEndpoint" => new OpenAiCompatibleHttpAiProvider(settings, httpHandler),
            _ => DisabledAiProvider.Instance
        };
    }
}

public sealed class DisabledAiProvider : IAiProvider
{
    public static DisabledAiProvider Instance { get; } = new();
    public string ProviderId => "Off";
    public bool IsEnabled => false;

    public Task<AiCompletionResponse> CompleteAsync(AiCompletionRequest request, CancellationToken ct = default) =>
        throw new InvalidOperationException("O provedor de IA está desativado por padrão. Ative-o explicitamente nas configurações de IA.");
}

/// <summary>
/// Provedor local determinístico e 100% offline para sugestões de texto alternativo e dados sensíveis.
/// </summary>
public sealed partial class LocalOfflineAiProvider(string modelName = "local-heuristic-v1") : IAiProvider
{
    public string ProviderId => "LocalHeuristic";
    public bool IsEnabled => true;

    public Task<AiCompletionResponse> CompleteAsync(AiCompletionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        string json;
        if (string.Equals(request.TaskKind, "alt-text", StringComparison.OrdinalIgnoreCase))
        {
            var payload = JsonNode.Parse(request.UserPrompt)?.AsArray() ?? [];
            var suggestions = new JsonArray();
            foreach (var item in payload)
            {
                int page = (int?)item?["page"] ?? 1;
                int figureIndex = (int?)item?["figureIndex"] ?? 1;
                var context = ((string?)item?["context"] ?? "").Trim();
                int width = (int?)item?["width"] ?? 0;
                int height = (int?)item?["height"] ?? 0;

                var preview = context.Length > 90 ? context[..90].TrimEnd() + "…" : context;
                var desc = string.IsNullOrWhiteSpace(preview)
                    ? $"Figura {figureIndex} na página {page} ({width}×{height} px)."
                    : $"Figura {figureIndex} na página {page} relacionada a: {preview}";

                suggestions.Add(new JsonObject
                {
                    ["page"] = page,
                    ["figureIndex"] = figureIndex,
                    ["altText"] = desc
                });
            }
            json = suggestions.ToJsonString();
        }
        else if (string.Equals(request.TaskKind, "redact-suggest", StringComparison.OrdinalIgnoreCase))
        {
            var payload = JsonNode.Parse(request.UserPrompt)?.AsArray() ?? [];
            var findings = new JsonArray();
            foreach (var item in payload)
            {
                int page = (int?)item?["page"] ?? 1;
                var text = (string?)item?["text"] ?? "";
                AddMatches(findings, page, text, "CPF", CpfRegex(), "Possível CPF detectado");
                AddMatches(findings, page, text, "CNPJ", CnpjRegex(), "Possível CNPJ detectado");
                AddMatches(findings, page, text, "E-mail", EmailRegex(), "Endereço de e-mail pessoal/corporativo");
                AddMatches(findings, page, text, "Telefone", PhoneRegex(), "Número de telefone detectado");
            }
            json = findings.ToJsonString();
        }
        else if (string.Equals(request.TaskKind, "translate", StringComparison.OrdinalIgnoreCase))
        {
            var payload = JsonNode.Parse(request.UserPrompt);
            var targetLang = (string?)payload?["targetLanguage"] ?? "en-US";
            var pages = payload?["pages"]?.AsArray() ?? [];
            var translated = new JsonArray();
            foreach (var p in pages)
            {
                int num = (int?)p?["page"] ?? 1;
                var src = (string?)p?["text"] ?? "";
                translated.Add(new JsonObject
                {
                    ["page"] = num,
                    ["translatedText"] = TranslateOfflineText(src, targetLang)
                });
            }
            json = translated.ToJsonString();
        }
        else if (string.Equals(request.TaskKind, "plan-commands", StringComparison.OrdinalIgnoreCase))
        {
            json = PlanCommandsOffline(request.UserPrompt).ToJsonString();
        }
        else
        {
            json = "[]";
        }

        return Task.FromResult(new AiCompletionResponse(json, ProviderId, modelName));
    }

    private static string TranslateOfflineText(string text, string targetLang)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        bool toEn = targetLang.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        bool toEs = targetLang.StartsWith("es", StringComparison.OrdinalIgnoreCase);

        var pairs = toEn
            ? new (string Src, string Dst)[]
            {
                ("Contrato", "Contract"), ("Fatura", "Invoice"), ("Relatório", "Report"), ("Relatorio", "Report"),
                ("Página", "Page"), ("Confidencial", "Confidential"), ("Documento", "Document"),
                ("Cláusula", "Clause"), ("Pagamento", "Payment"), ("Prazo", "Deadline"),
                ("de", "of"), ("do", "of the"), ("da", "of the"), ("para", "for"), ("e", "and")
            }
            : toEs
            ? new (string Src, string Dst)[]
            {
                ("Contrato", "Contrato"), ("Fatura", "Factura"), ("Relatório", "Informe"), ("Relatorio", "Informe"),
                ("Página", "Página"), ("Confidencial", "Confidencial"), ("Documento", "Documento"),
                ("Pagamento", "Pago"), ("Prazo", "Plazo"), ("para", "para")
            }
            : Array.Empty<(string, string)>();

        var result = text;
        foreach (var (src, dst) in pairs)
            result = Regex.Replace(result, $@"\b{Regex.Escape(src)}\b", dst, RegexOptions.IgnoreCase);
        return $"[{targetLang}] {result}";
    }

    private static JsonArray PlanCommandsOffline(string instruction)
    {
        var steps = new JsonArray();
        var lower = instruction.ToLowerInvariant();

        var titleMatch = Regex.Match(instruction, @"(?:t[ií]tulo|title)\s+[""']?([^""'\n,;]+?)(?=\s+(?:e\s+|and\s+|$)|[""',;]|$)", RegexOptions.IgnoreCase);
        if (titleMatch.Success)
            steps.Add(new JsonObject { ["step"] = "set_title", ["arg"] = titleMatch.Groups[1].Value.Trim() });

        var langMatch = Regex.Match(instruction, @"(?:idioma|language)\s+([a-z]{2}(?:-[A-Z]{2})?)", RegexOptions.IgnoreCase);
        if (langMatch.Success)
            steps.Add(new JsonObject { ["step"] = "set_language", ["arg"] = langMatch.Groups[1].Value.Trim() });

        var footerMatch = Regex.Match(instruction, @"(?:rodap[eé]|footer)\s+[""']?([^""'\n,;]+)[""']?", RegexOptions.IgnoreCase);
        if (footerMatch.Success)
            steps.Add(new JsonObject { ["step"] = "add_footer", ["arg"] = footerMatch.Groups[1].Value.Trim() });

        var wmMatch = Regex.Match(instruction, @"(?:marca d['’]água|watermark)\s+[""']?([^""'\n,;]+)[""']?", RegexOptions.IgnoreCase);
        if (wmMatch.Success)
            steps.Add(new JsonObject { ["step"] = "add_watermark", ["arg"] = wmMatch.Groups[1].Value.Trim() });

        if (lower.Contains("ocr") || lower.Contains("reconhecer"))
            steps.Add(new JsonObject { ["step"] = "recognize_text" });
        if (lower.Contains("comprimir") || lower.Contains("reduzir") || lower.Contains("compactar"))
            steps.Add(new JsonObject { ["step"] = "reduce_file_size" });
        if (lower.Contains("linearizar") || lower.Contains("web"))
            steps.Add(new JsonObject { ["step"] = "linearize" });
        if (lower.Contains("pdf/a") || lower.Contains("arquivar"))
            steps.Add(new JsonObject { ["step"] = "pdfa2b" });
        if (lower.Contains("sanitizar") || lower.Contains("limpar"))
            steps.Add(new JsonObject { ["step"] = "sanitize" });
        if (lower.Contains("acess") || lower.Contains("tag"))
            steps.Add(new JsonObject { ["step"] = "autotag_document" });

        return steps;
    }

    private static void AddMatches(JsonArray target, int page, string text, string category, Regex regex, string reason)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in regex.Matches(text))
        {
            if (!seen.Add(m.Value)) continue;
            target.Add(new JsonObject
            {
                ["page"] = page,
                ["category"] = category,
                ["text"] = m.Value,
                ["reason"] = reason
            });
        }
    }

    [GeneratedRegex(@"\b\d{3}\.?\d{3}\.?\d{3}-?\d{2}\b")]
    private static partial Regex CpfRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9]{2}\.?[A-Za-z0-9]{3}\.?[A-Za-z0-9]{3}/?[A-Za-z0-9]{4}-?[0-9]{2}\b")]
    private static partial Regex CnpjRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?:\+55\s?)?(?:\(?\d{2}\)?\s?)?\d{4,5}-?\d{4}\b")]
    private static partial Regex PhoneRegex();
}

/// <summary>
/// Adaptador HTTP para endpoint próprio compatível com API /v1/chat/completions.
/// Nunca é ativado sem configuração explícita do usuário.
/// </summary>
public sealed class OpenAiCompatibleHttpAiProvider : IAiProvider
{
    private readonly AiProviderSettings _settings;
    private readonly HttpMessageHandler? _customHandler;

    public OpenAiCompatibleHttpAiProvider(AiProviderSettings settings, HttpMessageHandler? customHandler = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Uri.TryCreate(settings.EndpointUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Endpoint inválido para provedor OpenAI-compatível.", nameof(settings));
        }

        _settings = settings;
        _customHandler = customHandler;
    }

    public string ProviderId => "OpenAiCompatibleEndpoint";
    public bool IsEnabled => _settings.Enabled;

    public async Task<AiCompletionResponse> CompleteAsync(AiCompletionRequest request, CancellationToken ct = default)
    {
        if (!IsEnabled)
            throw new InvalidOperationException("O provedor de IA está desativado.");

        var endpoint = _settings.EndpointUrl.TrimEnd('/');
        if (!endpoint.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            endpoint += "/v1/chat/completions";

        using var client = _customHandler is null
            ? new HttpClient()
            : new HttpClient(_customHandler, disposeHandler: false);
        client.Timeout = TimeSpan.FromSeconds(45);

        if (!string.IsNullOrWhiteSpace(_settings.ApiKeyEnvVar))
        {
            var token = Environment.GetEnvironmentVariable(_settings.ApiKeyEnvVar);
            if (!string.IsNullOrWhiteSpace(token))
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var body = new JsonObject
        {
            ["model"] = _settings.ModelName,
            ["temperature"] = 0.1,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = request.UserPrompt })
        };

        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(endpoint, content, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var rawJson = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = JsonNode.Parse(rawJson) ?? throw new InvalidDataException("Resposta vazia do provedor de IA.");
        var reply = (string?)doc["choices"]?[0]?["message"]?["content"]
            ?? throw new InvalidDataException("Resposta JSON sem choices[0].message.content.");

        return new AiCompletionResponse(reply, ProviderId, _settings.ModelName);
    }
}
