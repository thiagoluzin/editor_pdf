using System.Text;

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
/// <b>Varredura de bytes, e isso e uma limitacao conhecida.</b> O marcador e
/// procurado no arquivo inteiro (Latin1), como sempre foi: um stream que
/// contivesse o <i>texto</i> <c>/ObjStm</c> daria falso positivo. A defesa nao
/// e adivinhar melhor — e o <see cref="EditableCopyPreparer"/>, que
/// <b>reconfere</b> o resultado e desiste em vez de entregar uma copia que
/// ainda nao grava.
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

        if (Contem(bytes, "/Encrypt"))
        {
            return new(
                RecusaDeGravacao.Criptografado,
                "criptografado",
                "PDF criptografado: o gravador incremental ainda nao preserva o crypt handler. " +
                "Descriptografe antes de editar (S15).",
                string.Empty);
        }

        if (Contem(bytes, "/Type/ObjStm") || Contem(bytes, "/Type /ObjStm"))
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

        if (Contem(bytes, "/Type/XRef") || Contem(bytes, "/Type /XRef"))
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

        if (!permitirPerdaDeAssinatura && (Contem(bytes, "/Type/Sig") || Contem(bytes, "/Type /Sig")))
        {
            return new(
                RecusaDeGravacao.Assinado,
                "assinado (/Sig)",
                "PDF assinado (/Sig): a edicao invalida a assinatura. Remova a assinatura " +
                "antes de editar (S15) ou confirme a perda explicitamente.",
                string.Empty);
        }

        if (Contem(bytes, "/Linearized"))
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

    /// <summary>Mede um PDF no disco. O arquivo inteiro passa pela varredura.</summary>
    /// <exception cref="IOException">O arquivo nao pode ser lido.</exception>
    public static SuporteDeGravacao AvaliarArquivo(string pdfPath, bool permitirPerdaDeAssinatura = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        return Avaliar(File.ReadAllBytes(pdfPath), permitirPerdaDeAssinatura);
    }

    /// <summary>
    /// O marcador aparece no arquivo? Latin1: um PDF nao e texto, mas os
    /// marcadores desta varredura sao ASCII e nao podem "casar" por acidente de
    /// encoding.
    /// </summary>
    internal static bool Contem(byte[] bytes, string token)
    {
        var needle = Encoding.Latin1.GetBytes(token);
        var last = bytes.Length - needle.Length;
        for (var i = 0; i <= last; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (bytes[i + j] != needle[j]) { match = false; break; }
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }
}
