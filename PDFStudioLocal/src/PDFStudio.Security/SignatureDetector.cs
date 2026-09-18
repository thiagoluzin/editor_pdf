using System.Text;
using System.Text.Json;

namespace PDFStudio.Security;

/// <summary>
/// O que se descobriu sobre assinatura digital no arquivo.
/// </summary>
/// <param name="Arquivo">Caminho inspecionado.</param>
/// <param name="Assinado">Existe assinatura no documento.</param>
/// <param name="CamposAssinatura">Quantos campos de assinatura foram achados.</param>
/// <param name="Origem">
/// Como se chegou à resposta: <c>qpdf --json</c>, <c>varredura</c> (bytes) ou
/// <c>indisponivel</c>. Explicito porque as duas fontes têm confiança diferente.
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
        ? "Este documento é assinado digitalmente. Qualquer edição invalida a " +
          "assinatura atual, e não há como preservá-la nem revalidá-la sem a " +
          "chave de quem assinou."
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
/// <remarks>
/// <para>
/// <b>Por que o <c>--json</c> do qpdf é a fonte preferida.</b> A alternativa
/// óbvia é varrer os bytes à procura de <c>/Type /Sig</c>. Funciona no arquivo
/// simples e falha no real: objetos dentro de <c>/ObjStm</c> estão comprimidos,
/// então a assinatura simplesmente não aparece no texto cru — exatamente o caso
/// de um PDF moderno. O <c>--json</c> devolve o formulário já interpretado, com
/// <c>"fieldtype": "/Sig"</c> por campo, e não se importa com compressão.
/// Medido nesta sessão com um PDF assinado montado à mão.
/// </para>
/// <para>
/// <b>A varredura continua existindo como plano B</b> para quando o qpdf não
/// está instalado. Ela enxerga menos, não enxerga errado: um <c>/Type /Sig</c>
/// no arquivo cru é assinatura. O que ela não pode é garantir a ausência.
/// </para>
/// <para>
/// <b>Nenhuma validação de certificado.</b> Conferir se a cadeia é confiável
/// exigiria rede (OCSP/CRL) ou um repositório de autoridades, e a sessão
/// proíbe chamada de rede sem consentimento. Detectamos a <b>presença</b>, que
/// é local e suficiente para avisar antes de editar.
/// </para>
/// </remarks>
public sealed class SignatureDetector : ISignatureDetector
{
    /// <summary>Marcações procuradas no arquivo cru, em ordem de confiança.</summary>
    private static readonly string[] Marcacoes =
    [
        "/Type/Sig",
        "/Type /Sig",
        "/SigFlags",
    ];

    private readonly QpdfSecurityRunner _runner;

    /// <param name="executablePath">
    /// Caminho do qpdf. Nulo (o padrão): procura em <c>PDFSTUDIO_QPDF</c> e
    /// depois em <c>native/qpdf/</c>. Sem o qpdf, a detecção cai na varredura
    /// de bytes — enxerga menos, não enxerga errado.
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

        // O --json enxerga dentro de ObjStm; a varredura enxerga o que sobrou
        // em claro. Quando o --json respondeu e não achou nada, ainda assim
        // vale olhar os bytes: um /Type /Sig fora de AcroForm (DocMDP em /Perms,
        // por exemplo) não aparece como campo de formulário.
        var porBytes = PorVarredura(pdfPath, _runner.IsAvailable
            ? "o --json não acusou campo de assinatura"
            : "qpdf ausente");

        // Ninguém achou nada: devolve a leitura do método melhor, porque é ele
        // que sustenta o "não é assinado" — a varredura não garante ausência.
        return porBytes.Assinado ? porBytes : porJson ?? porBytes;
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

        arguments.Add("--json");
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
                    && string.Equals(tipo.GetString(), "/Sig", StringComparison.Ordinal))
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
    /// Plano B: procura as marcações no arquivo cru.
    /// </summary>
    /// <param name="pdfPath">Caminho do PDF.</param>
    /// <param name="detalhe">Por que está varrendo.</param>
    /// <returns>A informação encontrada.</returns>
    private static SignatureInfo PorVarredura(string pdfPath, string detalhe)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(pdfPath);
        }
        catch (IOException)
        {
            return new SignatureInfo(pdfPath, false, 0, "indisponivel", "Não foi possível ler o arquivo.");
        }

        var texto = Encoding.Latin1.GetString(bytes);
        var achou = false;
        foreach (var marcacao in Marcacoes)
        {
            if (texto.Contains(marcacao, StringComparison.Ordinal))
            {
                achou = true;
                break;
            }
        }

        return new SignatureInfo(
            pdfPath,
            Assinado: achou,
            CamposAssinatura: achou ? 1 : 0,
            Origem: "varredura",
            Detalhe: detalhe);
    }
}
