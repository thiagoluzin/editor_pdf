using System.Globalization;

namespace PDFStudio.Security;

/// <summary>
/// As quatro permissões que o usuário escolhe na tela, e nada mais.
/// </summary>
/// <param name="Imprimir">Imprimir o documento.</param>
/// <param name="Copiar">Copiar texto e imagens.</param>
/// <param name="Editar">Alterar o conteúdo.</param>
/// <param name="PreencherFormulario">Preencher campos de formulário.</param>
/// <remarks>
/// <b>Por que só quatro.</b> A especificação da S25 pede exatamente
/// "imprimir, copiar, editar, preencher formulário". O qpdf expõe nove
/// capacidades; traduzir as nove para a tela transformaria "proteger" em um
/// formulário de criptografia. As quatro cobrem o que alguém de fato quer
/// dizer quando pede para proteger um PDF.
/// </remarks>
public sealed record PdfPermissions(
    bool Imprimir = true,
    bool Copiar = true,
    bool Editar = true,
    bool PreencherFormulario = true)
{
    /// <summary>O padrão: o PDF protegido continua utilizável.</summary>
    public static PdfPermissions Padrao { get; } = new();

    /// <summary>
    /// O que alguém quer quando diz "só para leitura": lê e imprime, não mexe.
    /// </summary>
    public static PdfPermissions SomenteLeitura { get; } = new(
        Imprimir: true,
        Copiar: true,
        Editar: false,
        PreencherFormulario: false);

    /// <summary>
    /// Traduz as quatro permissões em flags do qpdf.
    /// </summary>
    /// <param name="bits">128 ou 256 (o comprimento da chave em uso).</param>
    /// <returns>Flags a colocar dentro do bloco <c>--encrypt ... --</c>.</returns>
    /// <remarks>
    /// <b>Medido, não deduzido da documentação.</b> A matriz
    /// <c>--modify</c> × <c>--form</c> foi executada nas seis combinações e as
    /// capacidades lidas de volta com <c>--json</c>: as duas flags são
    /// <b>ortogonais</b> — <c>--modify</c> governa
    /// <c>modify/modifyannotations/modifyassembly/modifyother</c> e
    /// <c>--form</c> governa <c>modifyforms</c> sozinho. Daí ser possível
    /// dizer "pode preencher formulário, mas não pode editar o texto"
    /// (<c>--modify=none --form=y</c>), que é justamente o caso de uso de
    /// contrato para assinatura.
    /// <para>
    /// <c>--accessibility</c> não é emitido de propósito: o qpdf deixa
    /// "extração para acessibilidade" liberada por padrão, e bloquear isso
    /// tornaria o documento ilegível para leitor de tela sem ganho de
    /// segurança algum — a restrição é voluntária do leitor de qualquer forma.
    /// </para>
    /// </remarks>
    public IReadOnlyList<string> Argumentos(int bits)
    {
        var argumentos = new List<string>(6)
        {
            "--print=" + (Imprimir ? "full" : "none"),
            "--modify=" + (Editar ? "all" : "none"),
            "--form=" + (PreencherFormulario ? "y" : "n"),
            "--extract=" + (Copiar ? "y" : "n"),
        };

        // 256 bits é AES por definição; 128 só é AES se pedido, e sem isso cai
        // em RC4 — fraco o bastante para não valer o nome "protegido".
        if (bits == 128)
        {
            argumentos.Add("--use-aes=y");
        }

        return argumentos;
    }
}

/// <summary>
/// O que o usuário pediu ao proteger um PDF.
/// </summary>
/// <param name="SenhaAbertura">
/// Senha para <b>abrir</b> o documento (a "user password" do qpdf). Nula ou
/// vazia: o arquivo abre livre e só as permissões são restritas.
/// </param>
/// <param name="SenhaPermissao">
/// Senha de <b>permissão</b> (a "owner password"). Quem a tem pode remover a
/// proteção e mudar as permissões.
/// </param>
/// <param name="Bits">Comprimento da chave: 128 ou 256.</param>
/// <param name="Permissoes">As quatro permissões escolhidas.</param>
public sealed record ProtectionOptions(
    string? SenhaAbertura = null,
    string? SenhaPermissao = null,
    int Bits = 256,
    PdfPermissions? Permissoes = null)
{
    public bool CriptografarMetadados { get; init; } = true;
    public bool SomenteAnexos { get; init; }
    /// <summary>Chaves aceitas. 40 bits fica de fora: é quebrável de propósito.</summary>
    public static IReadOnlyList<int> BitsAceitos { get; } = [128, 256];
}

/// <summary>
/// O pedido já resolvido em argumentos de qpdf, com os avisos que o usuário
/// precisa ouvir antes de confiar no resultado.
/// </summary>
/// <param name="SenhaUsuario">Senha de abertura a usar (nula = não pediu).</param>
/// <param name="SenhaProprietario">Senha de permissão a usar.</param>
/// <param name="Bits">Comprimento da chave.</param>
/// <param name="Permissoes">Permissões aplicadas.</param>
/// <param name="ExigeSenhaParaAbrir">Se o resultado deve pedir senha ao abrir.</param>
/// <param name="Avisos">
/// Ressalvas honestas sobre o que a proteção <b>não</b> garante. Nunca vazio
/// quando a proteção é mais fraca do que aparenta.
/// </param>
public sealed record ProtectionPlan(
    string? SenhaUsuario,
    string? SenhaProprietario,
    int Bits,
    PdfPermissions Permissoes,
    bool ExigeSenhaParaAbrir,
    IReadOnlyList<string> Avisos)
{
    public bool CriptografarMetadados { get; init; } = true;
    /// <summary>
    /// Monta os argumentos do bloco <c>--encrypt</c>, nesta ordem.
    /// </summary>
    /// <returns>Argumentos a colocar entre <c>--encrypt</c> e <c>--</c>.</returns>
    /// <remarks>
    /// <b>A ordem é obrigatória e foi medida:</b> as senhas precisam vir
    /// <b>antes</b> de <c>--bits</c>. Fora disso o qpdf recusa com
    /// "unknown argument". E <c>--allow-insecure</c>, quando houvesse, teria
    /// de vir <b>antes</b> do <c>--</c> que fecha o bloco — ao contrário do
    /// <c>--allow-weak-crypto</c>, que vai fora. Nós nunca o emitimos (ver
    /// <see cref="ProtectionPlanner"/>).
    /// </remarks>
    public IReadOnlyList<string> Argumentos()
    {
        var argumentos = new List<string>(8);

        if (SenhaUsuario is not null)
        {
            argumentos.Add("--user-password=" + SenhaUsuario);
        }

        if (SenhaProprietario is not null)
        {
            argumentos.Add("--owner-password=" + SenhaProprietario);
        }

        argumentos.Add("--bits=" + Bits.ToString(CultureInfo.InvariantCulture));
        argumentos.AddRange(Permissoes.Argumentos(Bits));
        if (!CriptografarMetadados) argumentos.Add("--cleartext-metadata");
        return argumentos;
    }
}

/// <summary>
/// Decide o que é honesto entregar a partir do que o usuário pediu.
/// </summary>
/// <remarks>
/// A parte mais importante desta sessão mora aqui, e não no subprocesso:
/// transformar um pedido ingênuo em um comando que produz proteção <b>real</b>.
/// </remarks>
public static class ProtectionPlanner
{
    /// <summary>
    /// Resolve <see cref="ProtectionOptions"/> em um <see cref="ProtectionPlan"/>.
    /// </summary>
    /// <param name="options">O que o usuário pediu.</param>
    /// <returns>O plano, com avisos sobre o que a proteção não garante.</returns>
    /// <exception cref="ArgumentException">
    /// Quando o pedido não produz proteção alguma (sem senha) ou pede uma chave
    /// que este projeto se recusa a escrever (40 bits).
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>A regra que motivou esta classe (medida, não suposta).</b> qpdf com
    /// 256 bits, senha de abertura e senha de proprietário <b>vazia</b> recusa:
    /// "a PDF with a non-empty user password and an empty owner password
    /// encrypted with a 256-bit key is insecure as it can be opened without a
    /// password". A saída é <c>--allow-insecure</c>. Geramos esse arquivo de
    /// propósito e o testamos: <b>ele abre sem pedir senha nenhuma</b>
    /// (<c>--show-npages</c> sai com 0). Ou seja, a flag existe para produzir
    /// um PDF que <b>parece</b> protegido e não está — a pior coisa que esta
    /// tela poderia entregar, porque o usuário sairia acreditando que protegeu.
    /// Nós nunca a emitimos: quando só há senha de abertura, a de permissão
    /// recebe o <b>mesmo</b> valor.
    /// </para>
    /// <para>
    /// <b>Por que senha de permissão igual à de abertura não é o mesmo defeito.</b>
    /// O qpdf também avisa que "user == owner" é inseguro, mas aí o motivo é
    /// outro e não evitável: se a única senha é a de abertura, quem abre
    /// necessariamente a conhece, logo necessariamente tem acesso total. Não
    /// existe arranjo que conceda "abre com senha" e ao mesmo tempo esconda
    /// permissões de quem a tem. A alternativa honesta é avisar, não fingir.
    /// </para>
    /// </remarks>
    public static ProtectionPlan Planejar(ProtectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!ProtectionOptions.BitsAceitos.Contains(options.Bits))
        {
            throw new ArgumentException(
                $"Chave de {options.Bits} bits não é aceita. Use 128 ou 256: " +
                "40 bits é quebrável em segundos e este editor se recusa a " +
                "produzir um arquivo que só finge estar protegido.",
                nameof(options));
        }

        var avisos = new List<string>();
        var abertura = string.IsNullOrWhiteSpace(options.SenhaAbertura)
            ? null
            : options.SenhaAbertura;
        var permissao = string.IsNullOrWhiteSpace(options.SenhaPermissao)
            ? null
            : options.SenhaPermissao;

        if (abertura is null && permissao is null)
        {
            throw new ArgumentException(
                "Sem senha não há o que proteger: informe a senha de abertura, " +
                "a de permissão, ou as duas.",
                nameof(options));
        }

        if (abertura is not null && permissao is null)
        {
            // Nunca --allow-insecure: ver o comentário da classe.
            permissao = abertura;
            avisos.Add(
                "A senha de permissão fica igual à de abertura: quem abrir o " +
                "arquivo pode também remover a proteção. Para evitar isso, " +
                "defina uma senha de permissão diferente.");
        }
        else if (abertura is null)
        {
            avisos.Add(
                "Só há senha de permissão: o arquivo abre sem pedir senha. As " +
                "restrições escolhidas dependem de o leitor respeitá-las — " +
                "nem todos respeitam.");
        }

        avisos.Add(
            "Criptografia protege o arquivo, não a pessoa: quem receber a " +
            "senha tem acesso completo. Não há como recuperar senha perdida.");

        return new ProtectionPlan(
            SenhaUsuario: abertura,
            SenhaProprietario: permissao,
            Bits: options.Bits,
            Permissoes: options.Permissoes ?? PdfPermissions.Padrao,
            ExigeSenhaParaAbrir: abertura is not null,
            Avisos: avisos) { CriptografarMetadados = options.CriptografarMetadados };
    }
}
