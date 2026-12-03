using System.Globalization;

namespace PDFStudio.Security;

/// <summary>
/// O estado de proteção de um PDF, lido do próprio arquivo.
/// </summary>
/// <param name="Arquivo">Caminho inspecionado.</param>
/// <param name="IsEncrypted">O arquivo tem criptografia.</param>
/// <param name="ExigeSenhaParaAbrir">
/// O arquivo realmente pede senha ao ser aberto. Falso para PDF que só restringe
/// permissões (abre livre, com as restrições "por educação" do leitor).
/// </param>
/// <param name="SenhaConferiu">
/// A senha informada (ou a ausência dela) foi aceita. Falso = senha errada.
/// </param>
/// <param name="SenhaEhDeProprietario">
/// Verdadeiro quando a senha aceita é a de permissão (dono), falso quando é a de
/// abertura, nulo quando não há senha ou ela não foi aceita.
/// </param>
/// <param name="Bits">
/// Comprimento da chave <b>derivado</b> da revisão: 256 para R≥5, 128 para R=4.
/// Nulo quando a revisão não distingue (R=2/R=3, que admitem 40 e 128).
/// </param>
/// <param name="Revisao">O <c>/R</c> do dicionário de criptografia.</param>
/// <param name="Metodo">Método de cifragem dos streams (ex.: <c>AESv3</c>).</param>
/// <param name="Permissoes">As quatro permissões como estão no arquivo.</param>
/// <param name="Mensagem">Mensagem clara para o usuário; nunca contém senha.</param>
/// <param name="LeituraOk">
/// A proteção foi <b>lida</b>. Falso significa "não sei": arquivo ausente,
/// danificado, ou o qpdf não conseguiu abri-lo. Nesse caso nenhum dos outros
/// campos deve ser tratado como fato — ver <see cref="Interpretar"/>.
/// </param>
public sealed record ProtectionStatus(
    string Arquivo,
    bool IsEncrypted,
    bool ExigeSenhaParaAbrir,
    bool SenhaConferiu,
    bool? SenhaEhDeProprietario,
    int? Bits,
    int? Revisao,
    string? Metodo,
    PdfPermissions? Permissoes,
    string? Mensagem,
    bool LeituraOk = true,
    bool SomenteAnexosCriptografados = false,
    string? MetodoAnexos = null)
{
    /// <summary>
    /// Os campos descrevem o arquivo? Quando a leitura falhou, tudo o mais é
    /// palpite — e palpite sobre "está protegido" é o que faz a tela pedir uma
    /// senha que não existe.
    /// </summary>
    public bool Confiavel => LeituraOk;
    /// <summary>
    /// Traduz a saída do <c>qpdf --show-encryption</c> em estado.
    /// </summary>
    /// <param name="arquivo">Caminho inspecionado (só para identificação).</param>
    /// <param name="saida">Saída padrão do qpdf.</param>
    /// <returns>O estado interpretado.</returns>
    /// <remarks>
    /// <para>
    /// <b>A armadilha que esta função existe para não cair.</b> O
    /// <c>--show-encryption</c> sai com <b>código 0</b> tanto para "arquivo sem
    /// criptografia" quanto para "senha errada". Medido: com senha errada ele
    /// imprime <c>Incorrect password supplied</c> e sai com 0. Quem usar o
    /// código de saída como "deu certo" vai tratar PDF protegido como
    /// desprotegido — o erro na direção mais perigosa possível.
    /// </para>
    /// <para>
    /// <b>Como "exige senha" é medido sem ter a senha.</b> Chamamos o qpdf
    /// <b>sem</b> senha. Se a saída diz <c>Incorrect password supplied</c>, a
    /// senha vazia foi rejeitada — logo o arquivo pede senha. Se diz
    /// <c>Supplied password is user password</c>, a senha vazia bastou, e o
    /// arquivo abre livre. É uma medição, não uma dedução do cabeçalho.
    /// </para>
    /// </remarks>
    public static ProtectionStatus Interpretar(string arquivo, string saida)
    {
        var texto = saida ?? string.Empty;

        // MEDIDO: num arquivo que não é PDF, o qpdf sai com 2 e NAO escreve
        // nada em stdout. Sem esta guarda, o texto vazio cairia no ramo de
        // baixo e o arquivo ilegível seria descrito como "protegido, abre sem
        // senha" — a tela pediria uma senha que não existe. A ausência de
        // resposta é ausência de resposta: nunca é "não tem senha".
        if (string.IsNullOrWhiteSpace(texto))
        {
            return new ProtectionStatus(
                Arquivo: arquivo,
                IsEncrypted: false,
                ExigeSenhaParaAbrir: false,
                SenhaConferiu: false,
                SenhaEhDeProprietario: null,
                Bits: null,
                Revisao: null,
                Metodo: null,
                Permissoes: null,
                Mensagem: "Não foi possível ler a proteção deste arquivo.",
                LeituraOk: false);
        }

        if (texto.TrimStart().StartsWith("File is not encrypted", StringComparison.Ordinal))
        {
            return new ProtectionStatus(
                Arquivo: arquivo,
                IsEncrypted: false,
                ExigeSenhaParaAbrir: false,
                SenhaConferiu: true,
                SenhaEhDeProprietario: null,
                Bits: null,
                Revisao: null,
                Metodo: null,
                Permissoes: null,
                Mensagem: "O arquivo não é protegido por senha.");
        }

        var exigeSenha = texto.Contains("Incorrect password supplied", StringComparison.Ordinal);
        bool? ehProprietario = texto.Contains(
            "Supplied password is owner password", StringComparison.Ordinal)
            ? true
            : texto.Contains("Supplied password is user password", StringComparison.Ordinal)
                ? false
                : null;

        var revisao = LerNumero(texto, "R =");
        var metodoStreams = LerValorCampo(texto, "stream encryption method:");
        var metodoStrings = LerValorCampo(texto, "string encryption method:");
        var metodoAnexos = LerValorCampo(texto, "file encryption method:");
        bool somenteAnexos =
            string.Equals(metodoStreams, "none", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(metodoStrings, "none", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(metodoAnexos) &&
            !string.Equals(metodoAnexos, "none", StringComparison.OrdinalIgnoreCase);

        if (somenteAnexos)
            exigeSenha = false;

        var permissoes = new PdfPermissions(
            Imprimir: LerPermissao(texto, "print high resolution"),
            Copiar: LerPermissao(texto, "extract for any purpose"),
            Editar: LerPermissao(texto, "modify anything"),
            PreencherFormulario: LerPermissao(texto, "modify forms"));

        return new ProtectionStatus(
            Arquivo: arquivo,
            IsEncrypted: true,
            ExigeSenhaParaAbrir: exigeSenha,
            SenhaConferiu: !exigeSenha,
            SenhaEhDeProprietario: ehProprietario,
            Bits: DerivarBits(revisao),
            Revisao: revisao,
            Metodo: metodoStreams,
            Permissoes: permissoes,
            Mensagem: somenteAnexos
                ? "O PDF abre sem senha; apenas os arquivos anexados estão criptografados (/EFF)."
                : exigeSenha
                    ? "O arquivo é protegido e exige senha para abrir."
                    : "O arquivo é protegido, mas abre sem senha: só as permissões são restritas.",
            SomenteAnexosCriptografados: somenteAnexos,
            MetodoAnexos: metodoAnexos);
    }

    /// <summary>
    /// R≥5 implica chave de 256 bits; R=4 implica 128. R=2 e R=3 admitem 40 e
    /// 128, então não há como afirmar — devolve nulo em vez de chutar.
    /// </summary>
    /// <param name="revisao">O <c>/R</c> lido do arquivo.</param>
    /// <returns>Comprimento da chave, ou nulo quando não dá para saber.</returns>
    internal static int? DerivarBits(int? revisao) => revisao switch
    {
        >= 5 => 256,
        4 => 128,
        _ => null,
    };

    private static int? LerNumero(string texto, string marcador)
    {
        foreach (var linha in Linhas(texto))
        {
            if (!linha.StartsWith(marcador, StringComparison.Ordinal))
            {
                continue;
            }

            var valor = linha[(marcador.Length)..].Trim();
            if (int.TryParse(valor, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numero))
            {
                return numero;
            }
        }

        return null;
    }

    private static string? LerValorCampo(string texto, string marcador)
    {
        foreach (var linha in Linhas(texto))
        {
            if (linha.StartsWith(marcador, StringComparison.Ordinal))
            {
                var valor = linha[marcador.Length..].Trim();
                return valor.Length == 0 ? null : valor;
            }
        }

        return null;
    }

    /// <summary>
    /// Lê uma permissão. <b>Ausência da linha significa permitido</b>: o qpdf
    /// só imprime a linha quando a restrição existe no arquivo.
    /// </summary>
    /// <param name="texto">Saída do <c>--show-encryption</c>.</param>
    /// <param name="capacidade">Nome da capacidade (ex.: <c>modify forms</c>).</param>
    /// <returns>Verdadeiro quando a capacidade está liberada.</returns>
    private static bool LerPermissao(string texto, string capacidade)
    {
        var procurado = capacidade + ":";
        foreach (var linha in Linhas(texto))
        {
            if (!linha.StartsWith(procurado, StringComparison.Ordinal))
            {
                continue;
            }

            var valor = linha[procurado.Length..].Trim();
            return !valor.Equals("not allowed", StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private static IEnumerable<string> Linhas(string texto) =>
        texto.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(l => l.Trim());
}
