using System.Text;
using PDFStudio.Security;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.CrossReference;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Editing;

/// <summary>Por que o gravador incremental recusa um PDF.</summary>
/// <remarks>
/// <b>A lista e o veredito da S12, com nome.</b> O gravador recusava por
/// marcador (uma excecao com uma frase) e nada mais sabia disso: a tela
/// descobria a recusa no <c>Ctrl+S</c>, com o trabalho ja feito. Aqui o motivo
/// vira um valor, para quem pergunta poder decidir <b>antes</b>.
/// </remarks>
public enum RecusaDeGravacao
{
    /// <summary>Nada: o arquivo pode ser gravado por atualizacao incremental.</summary>
    Nenhuma = 0,

    /// <summary><c>/Type /ObjStm</c>: objetos comprimidos dentro de streams (PDF 1.5+).</summary>
    ObjetosComprimidos,

    /// <summary><c>/Type /XRef</c>: tabela de referencias cruzadas em stream, nao em tabela.</summary>
    XRefStream,

    /// <summary><c>/Linearized</c>: dica de carregamento progressivo no inicio do arquivo.</summary>
    Linearizado,

    /// <summary><c>/Encrypt</c>: criptografado. O caminho e o fluxo de senha (S25).</summary>
    Criptografado,

    /// <summary><c>/Type /Sig</c>: assinado. Editar invalida a assinatura (S25 confirma).</summary>
    Assinado,
}

/// <summary>
/// O que o gravador incremental faz com um PDF — a <b>mesma medida</b> que a
/// tela consulta ao abrir.
/// </summary>
/// <remarks>
/// <para>
/// <b>Uma medida, dois consumidores, nenhuma divergencia possivel.</b> O
/// <see cref="IncrementalPatchWriter"/> recusa por esta varredura; a abertura
/// pergunta por esta varredura. Duas listas de marcadores (uma no motor, outra
/// na tela) divergiriam no primeiro marcador novo — e o sintoma seria o pior
/// possivel: a tela promete gravacao, o <c>Ctrl+S</c> recusa.
/// </para>
/// <para>
/// A leitura estrutural examina o catálogo, o trailer e a tabela de referências.
/// Em arquivos danificados, a varredura de bytes fornece um diagnóstico conservador.
/// </para>
/// </remarks>
/// <param name="Recusa">O motivo, ou <see cref="RecusaDeGravacao.Nenhuma"/>.</param>
/// <param name="Rotulo">
/// Como o motivo se chama numa barra de status (curto, sem ponto final).
/// </param>
/// <param name="Mensagem">
/// O texto que a recusa lanca (<see cref="NotSupportedException"/>). Vazio
/// quando o arquivo e gravavel.
/// </param>
/// <param name="Explicacao">
/// Como o motivo se explica na pergunta da abertura, terminando antes do ponto
/// final: <c>"'{arquivo}' " + Explicacao + "."</c>. Vazio quando nao ha o que
/// perguntar.
/// </param>
public sealed record SuporteDeGravacao(
    RecusaDeGravacao Recusa,
    string Rotulo,
    string Mensagem,
    string Explicacao)
{
    /// <summary>O arquivo passa pelo gravador incremental.</summary>
    public bool PodeGravar => Recusa == RecusaDeGravacao.Nenhuma;

    /// <summary>
    /// O qpdf embarcado prepara uma copia gravavel deste arquivo.
    /// </summary>
    /// <remarks>
    /// <b>Tres marcadores, um comando — medido em 2026-09-21 (qpdf 12.4.1).</b>
    /// <c>--object-streams=disable</c> reescreve o arquivo sem
    /// <c>/ObjStm</c>, <b>sem</b> <c>/Type /XRef</c> e <b>sem</b>
    /// <c>/Linearized</c>, e o <c>--check</c> do proprio qpdf aprova o
    /// resultado. Ficam de fora, de proposito: criptografado (quem resolve e o
    /// fluxo de senha da S25) e assinado (tirar a assinatura em silencio seria
    /// decisao de seguranca, nao conveniencia).
    /// </remarks>
    public bool TemCopiaEditavel => Recusa is RecusaDeGravacao.ObjetosComprimidos
        or RecusaDeGravacao.XRefStream
        or RecusaDeGravacao.Linearizado;

    /// <summary>O arquivo e gravavel.</summary>
    public static SuporteDeGravacao Gravavel { get; } =
        new(RecusaDeGravacao.Nenhuma, "gravavel", string.Empty, string.Empty);

    /// <summary>
    /// A pergunta pronta para a abertura, ou <c>null</c> quando nao ha copia a
    /// preparar.
    /// </summary>
    /// <param name="nomeDoArquivo">Nome do arquivo (apenas para a mensagem).</param>
    /// <remarks>
    /// <b>O texto mora no motor, e nao na janela.</b> O mesmo motivo que fez o
    /// <see cref="RecoveryPrompt"/> existir: se a frase nasce no
    /// <c>MessageBox</c>, cada caminho de abertura inventa a sua — e a
    /// informacao que importa (o original nao e alterado, a copia e que passa a
    /// ser editada) sai diferente em cada uma.
    /// </remarks>
    public string? PerguntaDeCopiaEditavel(string nomeDoArquivo) =>
        TemCopiaEditavel
            ? $"'{nomeDoArquivo}' {Explicacao}.\n\n" +
              "Preparar agora uma copia editavel? O arquivo original NAO e alterado: " +
              "a copia e aberta no lugar dele e e nela que o Salvar grava."
            : null;

    /// <summary>Mede os bytes de um PDF ja carregado.</summary>
    /// <remarks>
    /// <b>A ordem segue a gravidade, e nao a ordem das linhas.</b> Criptografia
    /// primeiro (nada mais importa num arquivo que nao pode ser lido),
    /// depois os marcadores que o qpdf resolve, depois os que exigem decisao do
    /// usuario (assinatura) e por fim a linearizacao.
    /// </remarks>
    public static SuporteDeGravacao Avaliar(byte[] bytes, bool permitirPerdaDeAssinatura = false)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        return Avaliar(stream, permitirPerdaDeAssinatura);
    }

    internal static SuporteDeGravacao Avaliar(Stream stream, bool permitirPerdaDeAssinatura)
    {
        var features = ReadDocumentFeatures(stream) ?? Scan(stream);
        if (features.HasFlag(Features.Encrypted))
        {
            return new(
                RecusaDeGravacao.Criptografado,
                "criptografado",
                "PDF criptografado: o gravador incremental ainda nao preserva o crypt handler. " +
                "Descriptografe antes de editar (S15).",
                string.Empty);
        }

        if (!permitirPerdaDeAssinatura && (features & (Features.Signature | Features.Packed | Features.XrefStream)) != 0)
        {
            stream.Position = 0;
            var count = SignatureDetector.CountCurrentSignatures(stream);
            if (count > 0 || (count is null && features.HasFlag(Features.Signature)))
                return new(RecusaDeGravacao.Assinado, "assinado",
                    "Este PDF está assinado. Confirme antes de salvar alterações que possam invalidar a assinatura.", string.Empty);
        }

        if (features.HasFlag(Features.Packed))
        {
            return new(
                RecusaDeGravacao.ObjetosComprimidos,
                "objetos comprimidos (/ObjStm)",
                "PDF com /ObjStm (objetos comprimidos): o gravador incremental nao mexe dentro deles. " +
                "Abra o arquivo de novo: o aplicativo oferece preparar a copia editavel com o qpdf " +
                "que ele mesmo embarca (o original nao e alterado). Fora do aplicativo, o comando e " +
                "qpdf --object-streams=disable original.pdf editavel.pdf (S16).",
                "usa objetos comprimidos (/ObjStm) e o gravador incremental deste aplicativo nao " +
                "salva esse formato — a recusa so apareceria no Ctrl+S, com o trabalho ja feito");
        }

        if (features.HasFlag(Features.XrefStream))
        {
            return new(
                RecusaDeGravacao.XRefStream,
                "xref stream (/Type /XRef)",
                "PDF com xref stream (/Type /XRef): o gravador incremental so escreve xref tradicional. " +
                "Abra o arquivo de novo: o aplicativo oferece preparar a copia editavel com o qpdf " +
                "que ele mesmo embarca (S16).",
                "usa xref stream (/Type /XRef) e o gravador incremental deste aplicativo so escreve " +
                "xref tradicional — a recusa so apareceria no Ctrl+S, com o trabalho ja feito");
        }

        if (features.HasFlag(Features.Linearized))
        {
            return new(
                RecusaDeGravacao.Linearizado,
                "linearizado (/Linearized)",
                "PDF linearizado: o incremental quebra a dica de linearizacao. Abra o arquivo de " +
                "novo: o aplicativo oferece preparar a copia editavel com o qpdf que ele mesmo " +
                "embarca (S16).",
                "esta linearizado (/Linearized) e o gravador incremental quebraria a dica de " +
                "carregamento progressivo — a recusa so apareceria no Ctrl+S, com o trabalho ja feito");
        }

        return Gravavel;
    }

    /// <summary>Inspeciona o catálogo, o trailer e as referências cruzadas antes da gravação.</summary>
    /// <exception cref="IOException">O arquivo nao pode ser lido.</exception>
    public static SuporteDeGravacao AvaliarArquivo(string pdfPath, bool permitirPerdaDeAssinatura = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        using var stream = File.OpenRead(pdfPath);
        return Avaliar(stream, permitirPerdaDeAssinatura);
    }

    [Flags] private enum Features { None = 0, Encrypted = 1, Packed = 2, XrefStream = 4, Signature = 8, Linearized = 16 }
    private static readonly (Features Feature, byte[] Bytes)[] Markers =
    [
        (Features.Encrypted, "/Encrypt"u8.ToArray()),
        (Features.Packed, "/Type/ObjStm"u8.ToArray()), (Features.Packed, "/Type /ObjStm"u8.ToArray()),
        (Features.XrefStream, "/Type/XRef"u8.ToArray()), (Features.XrefStream, "/Type /XRef"u8.ToArray()),
        (Features.Signature, "/Sig"u8.ToArray()), (Features.Signature, "/ByteRange"u8.ToArray()),
        (Features.Linearized, "/Linearized"u8.ToArray())
    ];
    private static readonly int Overlap = Markers.Max(m => m.Bytes.Length) - 1;

    private static Features? ReadDocumentFeatures(Stream stream)
    {
        try
        {
            Span<byte> tail = stackalloc byte[(int)Math.Min(1024, stream.Length)];
            stream.Seek(-tail.Length, SeekOrigin.End);
            stream.ReadExactly(tail);
            if (!Encoding.Latin1.GetString(tail).TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal)) return null;

            stream.Position = 0;
            byte[] prefix = new byte[(int)Math.Min(4096, stream.Length)];
            stream.ReadExactly(prefix);
            var header = Encoding.Latin1.GetString(prefix);
            int at = PdfDictionaryText.SkipWhitespace(header, 0);
            for (int number = 0; number < 2 && at < header.Length && char.IsAsciiDigit(header[at]); number++)
            {
                while (at < header.Length && char.IsAsciiDigit(header[at])) at++;
                at = PdfDictionaryText.SkipWhitespace(header, at);
            }
            string first = "";
            if (header.AsSpan(at).StartsWith("obj", StringComparison.Ordinal))
            {
                int dict = PdfDictionaryText.SkipWhitespace(header, at + 3);
                if (header.AsSpan(dict).StartsWith("<<", StringComparison.Ordinal))
                    first = PdfDictionaryText.ReadBalancedDictionary(header, dict) ?? "";
            }
            stream.Position = 0;
            using var pdf = PdfDocument.Open(stream, PdfReadOptions.Create());
            var xref = pdf.Structure.CrossReferenceTable;
            var catalog = pdf.Structure.Catalog.CatalogDictionary;
            var flags = Features.None;
            if (pdf.IsEncrypted || pdf.Structure.Trailer.EncryptionToken is not null ||
                catalog.Data.ContainsKey("Encrypt")) flags |= Features.Encrypted;
            if (xref.ObjectOffsets.Values.Any(offset => offset.Type == XrefEntryType.ObjectStream)) flags |= Features.Packed;
            if (xref.Parts.Any(part => part.Type == CrossReferenceType.Stream)) flags |= Features.XrefStream;
            if (catalog.Data.ContainsKey("AcroForm") || catalog.Data.ContainsKey("Perms")) flags |= Features.Signature;
            if (PdfDictionaryText.FindTopLevelKey(first, "Linearized") >= 0) flags |= Features.Linearized;
            // If the alleged catalog is actually a stream descriptor, retain the repair diagnosis.
            if (catalog.Data.TryGetValue("Type", out var type) && type is NameToken name)
            {
                if (name.Data == "ObjStm") flags |= Features.Packed;
                if (name.Data == "XRef") flags |= Features.XrefStream;
            }
            return flags;
        }
        catch (PdfDocumentEncryptedException) { return Features.Encrypted; }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException or IOException)) { return null; }
        finally { stream.Position = 0; }
    }

    private static Features Scan(Stream stream)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536 + Overlap);
        try
        {
            var features = Features.None;
            int retained = 0, read;
            while ((read = stream.Read(buffer, retained, 65536)) > 0)
            {
                var data = buffer.AsSpan(0, read + retained);
                foreach (var (flag, bytes) in Markers)
                    if ((features & flag) == 0 && data.IndexOf(bytes) >= 0) features |= flag;
                if (features.HasFlag(Features.Encrypted)) break;
                retained = Math.Min(data.Length, Overlap);
                data[^retained..].CopyTo(buffer);
            }
            return features;
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
    /// <summary>
    /// O marcador aparece no arquivo? Latin1: um PDF nao e texto, mas os
    /// marcadores desta varredura sao ASCII e nao podem "casar" por acidente de
    /// encoding.
    /// </summary>
    internal static bool Contem(byte[] bytes, string token) => bytes.AsSpan().IndexOf(Encoding.Latin1.GetBytes(token)) >= 0;
}
