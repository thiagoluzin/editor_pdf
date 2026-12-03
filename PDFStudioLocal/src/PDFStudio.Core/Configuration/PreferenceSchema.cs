using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PDFStudio.Core.Configuration;

public enum PreferenceFieldKind
{
    Boolean,
    Integer,
    Choice,
    Text
}

public sealed record PreferenceFieldSchema(
    string Key,
    string Section,
    string Label,
    string Description,
    PreferenceFieldKind Kind,
    object DefaultValue,
    int? Min = null,
    int? Max = null,
    IReadOnlyList<string>? Choices = null);

public sealed record PreferenceValidationResult(
    bool IsValid,
    object? NormalizedValue,
    string? ErrorMessage = null);

/// <summary>
/// Esquema declarativo de preferências do PDF Studio Local, usado para validar, exportar JSON Schema
/// e gerar controles de UI dinamicamente na janela de preferências.
/// </summary>
public sealed class PreferenceSchemaDocument
{
    public IReadOnlyList<PreferenceFieldSchema> Fields { get; }

    public PreferenceSchemaDocument(IReadOnlyList<PreferenceFieldSchema> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        Fields = fields;
    }

    public static PreferenceSchemaDocument Default { get; } = new(
    [
        new(
            "history_enabled",
            "Geral",
            "Manter histórico de documentos abertos",
            "Controla se arquivos recentes e abas abertas são gravados localmente.",
            PreferenceFieldKind.Boolean,
            true),
        new(
            "recent_count",
            "Geral",
            "Quantidade máxima de arquivos recentes",
            "Número máximo de entradas na lista de documentos recentes (0 a 50).",
            PreferenceFieldKind.Integer,
            24,
            Min: 0,
            Max: 50),
        new(
            "recovery_seconds",
            "Geral",
            "Intervalo de recuperação automática (segundos)",
            "Frequência em segundos do salvamento automático para recuperação após falha (1 a 3600).",
            PreferenceFieldKind.Integer,
            60,
            Min: 1,
            Max: 3600),
        new(
            "default_hand_tool",
            "Exibição",
            "Iniciar com ferramenta Mão ativa",
            "Define se a ferramenta de arraste é selecionada ao abrir documentos.",
            PreferenceFieldKind.Boolean,
            false),
        new(
            "show_page_shadows",
            "Exibição",
            "Exibir sombras ao redor das páginas",
            "Mostra sombreamento sutil ao redor das folhas renderizadas.",
            PreferenceFieldKind.Boolean,
            true),
        new(
            "js_enabled",
            "JavaScript & Segurança",
            "Permitir execução de JavaScript de formulário",
            "Habilita a execução no sandbox para scripts AcroForm e ações de documento.",
            PreferenceFieldKind.Boolean,
            true),
        new(
            "protected_view_mode",
            "JavaScript & Segurança",
            "Modo padrão do Modo Protegido",
            "Define quando abrir PDFs com restrições de segurança reforçadas.",
            PreferenceFieldKind.Choice,
            "UntrustedOnly",
            Choices: ["Off", "UntrustedOnly", "AllFiles"]),
        new(
            "block_risky_attachments",
            "JavaScript & Segurança",
            "Bloquear anexos potencialmente perigosos",
            "Impede abertura automática de anexos executáveis ou scripts.",
            PreferenceFieldKind.Boolean,
            true),
        new(
            "verify_signatures_on_open",
            "Assinaturas",
            "Verificar assinaturas automaticamente ao abrir",
            "Valida assinaturas digitais incorporadas assim que um PDF é carregado.",
            PreferenceFieldKind.Boolean,
            true),
        new(
            "ui_language",
            "Idioma & Interface",
            "Idioma da interface (catálogo Fluent)",
            "Locale ativo nos catálogos .ftl do aplicativo.",
            PreferenceFieldKind.Choice,
            "pt-BR",
            Choices: ["pt-BR", "en-US", "es-ES", "ar", "he"]),
        new(
            "ui_direction",
            "Idioma & Interface",
            "Direção da interface (LTR/RTL)",
            "Auto acompanha o idioma selecionado (RTL para árabe e hebraico).",
            PreferenceFieldKind.Choice,
            "Auto",
            Choices: ["Auto", "LTR", "RTL"]),
        new(
            "default_image_dpi",
            "Conversão",
            "Resolução padrão ao exportar imagens (DPI)",
            "DPI usado na exportação de páginas para PNG/JPEG/TIFF (72 a 1200).",
            PreferenceFieldKind.Integer,
            300,
            Min: 72,
            Max: 1200),
        new(
            "embedded_index_auto_update",
            "Índice & Catálogo",
            "Atualizar índice de pesquisa incorporado ao salvar",
            "Mantém atualizado o índice de pesquisa textual embutido quando presente.",
            PreferenceFieldKind.Boolean,
            true)
    ]);

    public PreferenceFieldSchema? FindField(string key) =>
        Fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase));

    public static PreferenceValidationResult Validate(PreferenceFieldSchema field, object? rawValue)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (rawValue is JsonElement json)
            rawValue = ConvertJsonElement(field.Kind, json);

        switch (field.Kind)
        {
            case PreferenceFieldKind.Boolean:
                if (rawValue is bool b)
                    return new(true, b);
                if (rawValue is string bs && bool.TryParse(bs.Trim(), out var parsedBool))
                    return new(true, parsedBool);
                return new(false, null, $"O campo '{field.Label}' exige um valor booleano.");

            case PreferenceFieldKind.Integer:
                int intValue;
                if (rawValue is int i) intValue = i;
                else if (rawValue is long l && l is >= int.MinValue and <= int.MaxValue) intValue = (int)l;
                else if (rawValue is double d && Math.Abs(d % 1) < 1e-9 && d is >= int.MinValue and <= int.MaxValue) intValue = (int)d;
                else if (rawValue is string s && int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
                    intValue = parsedInt;
                else
                    return new(false, null, $"O campo '{field.Label}' exige um número inteiro.");

                if (field.Min.HasValue && intValue < field.Min.Value)
                    return new(false, null, $"O campo '{field.Label}' deve ser >= {field.Min.Value}.");
                if (field.Max.HasValue && intValue > field.Max.Value)
                    return new(false, null, $"O campo '{field.Label}' deve ser <= {field.Max.Value}.");
                return new(true, intValue);

            case PreferenceFieldKind.Choice:
                var choiceStr = rawValue?.ToString()?.Trim() ?? "";
                if (field.Choices is { Count: > 0 })
                {
                    var match = field.Choices.FirstOrDefault(c => string.Equals(c, choiceStr, StringComparison.OrdinalIgnoreCase));
                    if (match is null)
                        return new(false, null, $"Valor '{choiceStr}' inválido para '{field.Label}'. Opções: {string.Join(", ", field.Choices)}.");
                    return new(true, match);
                }
                return new(true, choiceStr);

            case PreferenceFieldKind.Text:
                return new(true, rawValue?.ToString() ?? "");

            default:
                return new(false, null, "Tipo de preferência desconhecido.");
        }
    }

    public JsonObject ExportJsonSchema()
    {
        var properties = new JsonObject();
        foreach (var field in Fields)
        {
            var prop = new JsonObject
            {
                ["title"] = field.Label,
                ["description"] = field.Description,
                ["x-section"] = field.Section,
                ["default"] = JsonValue.Create(field.DefaultValue)
            };

            switch (field.Kind)
            {
                case PreferenceFieldKind.Boolean:
                    prop["type"] = "boolean";
                    break;
                case PreferenceFieldKind.Integer:
                    prop["type"] = "integer";
                    if (field.Min.HasValue) prop["minimum"] = field.Min.Value;
                    if (field.Max.HasValue) prop["maximum"] = field.Max.Value;
                    break;
                case PreferenceFieldKind.Choice:
                    prop["type"] = "string";
                    if (field.Choices is { Count: > 0 })
                    {
                        var choices = new JsonArray();
                        foreach (var choice in field.Choices) choices.Add(choice);
                        prop["enum"] = choices;
                    }
                    break;
                case PreferenceFieldKind.Text:
                    prop["type"] = "string";
                    break;
            }

            properties[field.Key] = prop;
        }

        return new JsonObject
        {
            ["$schema"] = "http://json-schema.org/draft-07/schema#",
            ["title"] = "PDF Studio Local Preferences",
            ["type"] = "object",
            ["properties"] = properties
        };
    }

    internal static object? ConvertJsonElement(PreferenceFieldKind kind, JsonElement element) =>
        kind switch
        {
            PreferenceFieldKind.Boolean when element.ValueKind is JsonValueKind.True or JsonValueKind.False => element.GetBoolean(),
            PreferenceFieldKind.Integer when element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var n) => n,
            PreferenceFieldKind.Choice or PreferenceFieldKind.Text when element.ValueKind == JsonValueKind.String => element.GetString(),
            _ => element.ToString()
        };
}
