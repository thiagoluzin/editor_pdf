using System.Text.Json;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Security;

/// <summary>
/// O que se descobriu sobre assinatura digital no arquivo.
/// </summary>
/// <param name="Arquivo">Caminho inspecionado.</param>
/// <param name="Assinado">Existe assinatura no documento.</param>
/// <param name="CamposAssinatura">Quantos campos de assinatura foram achados.</param>
/// <param name="Origem">
/// Origem da inspeção estrutural ou indicação de que o arquivo estava indisponível.
/// </param>
/// <param name="Detalhe">Complemento (erro de leitura, método usado).</param>
public sealed record SignatureInfo(
    string Arquivo,
    bool Assinado,
    int CamposAssinatura,
    string Origem,
    string? Detalhe = null)
{
    /// <summary>O texto da faixa que a UI mostra no topo da janela.</summary>
    public string? Faixa => Assinado ? "DOCUMENTO ASSINADO DIGITALMENTE" : null;

    /// <summary>
    /// O aviso que precisa aparecer <b>antes</b> de qualquer edição.
    /// </summary>
    /// <remarks>
    /// <b>Por que a palavra "invalidada" e não "preservada".</b> Uma assinatura
    /// PDF cobre um intervalo de bytes do arquivo (<c>/ByteRange</c>). Mudar um
    /// único byte dentro desse intervalo quebra o hash. Não existe "editar e
    /// manter a assinatura" — existe assinar de novo, com a chave de quem
    /// assinou, que não é nossa. Dizer outra coisa na tela seria mentir sobre a
    /// garantia que o usuário imagina ter.
    /// </remarks>
    public string? AvisoAntesDeEditar => Assinado
        ? "Este documento contém uma assinatura digital. Ela cobre a revisão assinada. " +
          "Salvar alterações pode invalidar a assinatura ou fazer o verificador indicar alterações posteriores."
        : null;
}

/// <summary>Detecta assinatura digital sem validar certificado.</summary>
public interface ISignatureDetector
{
    /// <summary>O qpdf está disponível (habilita a leitura semântica).</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Procura assinatura no arquivo.
    /// </summary>
    /// <param name="pdfPath">Caminho do PDF.</param>
    /// <param name="senha">Senha, se o arquivo for protegido.</param>
    /// <returns>O que foi encontrado.</returns>
    SignatureInfo Detect(string pdfPath, string? senha = null);
}

/// <inheritdoc cref="ISignatureDetector"/>
/// <remarks>O qpdf lê os valores atuais dos campos de assinatura. O PdfPig resolve as assinaturas de certificação do catálogo e permite ler os campos quando o qpdf está indisponível.</remarks>
public sealed class SignatureDetector : ISignatureDetector
{
    private readonly QpdfSecurityRunner _runner;

    /// <param name="executablePath">
    /// Caminho do qpdf. Nulo (o padrão): procura em <c>PDFSTUDIO_QPDF</c> e
    /// depois em <c>native/qpdf/</c>. O catálogo PDF também pode ser inspecionado diretamente.
    /// </param>
    /// <param name="timeout">Teto de execução.</param>
    public SignatureDetector(string? executablePath = null, TimeSpan? timeout = null)
    {
        _runner = new QpdfSecurityRunner(
            executablePath ?? QpdfSecurityRunner.ResolveExecutable(), timeout);
    }

    /// <inheritdoc />
    public bool IsAvailable => _runner.IsAvailable;

    /// <inheritdoc />
    public SignatureInfo Detect(string pdfPath, string? senha = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);

        if (!File.Exists(pdfPath))
        {
            return new SignatureInfo(
                pdfPath, false, 0, "indisponivel", "Arquivo não encontrado.");
        }

        var porJson = _runner.IsAvailable ? TentarPorJson(pdfPath, senha) : null;
        if (porJson is { Assinado: true })
        {
            return porJson;
        }

        var catalog = ReadCatalog(pdfPath, senha, inspectFields: porJson is null);
        return catalog.Assinado ? catalog : porJson ?? catalog;
    }

    /// <summary>
    /// Lê o formulário via <c>--json</c> e conta campos <c>/Sig</c>.
    /// </summary>
    /// <param name="pdfPath">Caminho do PDF.</param>
    /// <param name="senha">Senha, quando o arquivo é protegido.</param>
    /// <returns>A informação, ou nula quando o JSON não veio legível.</returns>
    private SignatureInfo? TentarPorJson(string pdfPath, string? senha)
    {
        var arguments = new List<string>(3);
        if (!string.IsNullOrEmpty(senha))
        {
            arguments.Add("--password=" + senha);
        }

        arguments.Add("--warning-exit-0");
        arguments.Add("--json");
        arguments.Add("--json-key=acroform");
        arguments.Add(QpdfSecurityRunner.Normalize(pdfPath));

        QpdfSecurityResult resultado;
        try
        {
            resultado = _runner.Run(arguments);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (TimeoutException)
        {
            return null;
        }

        if (!resultado.Success)
        {
            return null;
        }

        var campos = ContarCamposDeAssinatura(resultado.StandardOutput);
        return new SignatureInfo(
            pdfPath,
            Assinado: campos > 0,
            CamposAssinatura: campos,
            Origem: "qpdf --json");
    }

    /// <summary>
    /// Conta campos cujo <c>fieldtype</c> é <c>/Sig</c>.
    /// </summary>
    /// <param name="json">Saída do <c>qpdf --json</c>.</param>
    /// <returns>Quantidade de campos de assinatura.</returns>
    /// <remarks>
    /// Qualquer falha de leitura devolve zero e o chamador cai na varredura —
    /// a detecção não pode derrubar o editor por causa de um JSON inesperado.
    /// </remarks>
    internal static int ContarCamposDeAssinatura(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return 0;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("acroform", out var acroform)
                || !acroform.TryGetProperty("fields", out var fields)
                || fields.ValueKind != JsonValueKind.Array)
            {
                return 0;
            }

            var contador = 0;
            foreach (var campo in fields.EnumerateArray())
            {
                if (campo.TryGetProperty("fieldtype", out var tipo)
                    && tipo.ValueKind == JsonValueKind.String
                    && string.Equals(tipo.GetString(), "/Sig", StringComparison.Ordinal)
                    && campo.TryGetProperty("value", out var value) && value.ValueKind is JsonValueKind.Object or JsonValueKind.String)
                {
                    contador++;
                }
            }

            return contador;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Lê os campos e as assinaturas do catálogo sem decodificar o conteúdo das páginas.
    /// </summary>
    /// <param name="pdfPath">Caminho do PDF.</param>
    /// <param name="password">Senha de abertura, quando fornecida.</param>
    /// <param name="inspectFields">Percorre os campos quando o qpdf está indisponível.</param>
    /// <returns>A informação encontrada.</returns>
    private static SignatureInfo ReadCatalog(string pdfPath, string? password, bool inspectFields)
    {
        try
        {
            using var stream = File.OpenRead(pdfPath);
            var count = CountCurrentSignatures(stream, password, inspectFields);
            return count.HasValue ? new(pdfPath, count > 0, count.Value, "catálogo PDF") :
                new(pdfPath, false, 0, "indisponivel", "Não foi possível ler as assinaturas do catálogo PDF.");
        }
        catch (IOException ex) { return new(pdfPath, false, 0, "indisponivel", ex.Message); }
    }

    public static int? CountCurrentSignatures(Stream stream, string? password = null, bool inspectFields = true)
    {
        try
        {
            using var pdf = PdfDocument.Open(stream, PdfReadOptions.Create(password));
            var catalog = pdf.Structure.Catalog.CatalogDictionary;
            var signatures = new HashSet<IToken>();
            var visited = new HashSet<IToken>();
            if (Value(catalog, "Perms") is DictionaryToken permissions)
                foreach (var item in permissions.Data.Values) AddSignature(item);
            if (inspectFields && Value(catalog, "AcroForm") is DictionaryToken form && Value(form, "Fields") is ArrayToken fields)
                foreach (var field in fields.Data) Visit(field, null, 0);

            return signatures.Count;

            IToken? Resolve(IToken? item) => item is IndirectReferenceToken reference
                ? pdf.Structure.GetObject(reference.Data)?.Data : item;
            IToken? Value(DictionaryToken dict, string name) => Resolve(dict.Data.GetValueOrDefault(NameToken.Create(name)));
            void AddSignature(IToken value)
            {
                if (Resolve(value) is DictionaryToken signature && Value(signature, "ByteRange") is ArrayToken &&
                    signature.Data.ContainsKey(NameToken.Create("Contents"))) signatures.Add(value);
            }
            void Visit(IToken entry, string? type, int depth)
            {
                if (depth > 128 || !visited.Add(entry) || Resolve(entry) is not DictionaryToken field) return;
                type = (Value(field, "FT") as NameToken)?.Data ?? type;
                if (type == "Sig" && field.Data.TryGetValue(NameToken.Create("V"), out var value)) AddSignature(value);
                if (Value(field, "Kids") is ArrayToken kids)
                    foreach (var kid in kids.Data) Visit(kid, type, depth + 1);
            }
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            return null;
        }
    }
}
