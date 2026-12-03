using PDFStudio.Security;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;
using Xunit;

namespace PDFStudio.Tests.Unit.Security;

/// <summary>
/// S25 — senha, permissões e assinatura: o que é honesto entregar.
/// </summary>
/// <remarks>
/// <b>O "outro leitor" dos testes é o PdfPig, de propósito.</b> A definição de
/// pronto diz "PDF não abre sem ela em outro leitor". Verificar com o próprio
/// qpdf que gerou o arquivo é circular; verificar com o PdfPig — outra
/// biblioteca, com outro decodificador — é independente. Quando o PdfPig lança
/// <see cref="PdfDocumentEncryptedException"/>, a proteção é real e não é o
/// nosso código dizendo que acredita ser.
/// </remarks>
public sealed class S25SecurityTests : IDisposable
{
    private const string SenhaAbertura = "abre-isto";
    private const string SenhaPermissao = "dona-do-arquivo";

    private readonly string _dir = Directory.CreateTempSubdirectory("s25-seguranca-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temporário de teste: não vale derrubar a suíte por isso.
        }
    }

    // ---------------------------------------------------------- redator puro

    [Fact]
    public void Redator_esconde_o_valor_da_senha()
    {
        var linha = SecretRedactor.Redigir($"--password={SenhaAbertura} --bits=256 --");

        Assert.DoesNotContain(SenhaAbertura, linha, StringComparison.Ordinal);
        Assert.Contains("--password=***", linha, StringComparison.Ordinal);
    }

    [Fact]
    public void Redator_esconde_as_tres_formas_de_senha()
    {
        var linha = SecretRedactor.Redigir(
            $"--user-password={SenhaAbertura} --owner-password={SenhaPermissao}");

        Assert.DoesNotContain(SenhaAbertura, linha, StringComparison.Ordinal);
        Assert.DoesNotContain(SenhaPermissao, linha, StringComparison.Ordinal);
    }

    [Fact]
    public void ContemSegredo_acha_a_senha_no_texto()
    {
        Assert.True(SecretRedactor.ContemSegredo($"abriu com {SenhaAbertura}", SenhaAbertura));
        Assert.False(SecretRedactor.ContemSegredo("abriu com ***", SenhaAbertura));
    }

    [Fact]
    public void ContemSegredo_com_senha_vazia_nao_acusa()
    {
        // Se "" contasse como vazamento, toda asserção passaria por acidente —
        // o mesmo defeito do teste da S24 que passava porque a fixture já era
        // JPEG. Senha vazia não é segredo: é ausência de segredo.
        Assert.False(SecretRedactor.ContemSegredo("qualquer texto", "   "));
        Assert.False(SecretRedactor.ContemSegredo("qualquer texto", null));
    }

    // ------------------------------------------------------------- planejador

    [Fact]
    public void Sem_senha_nao_ha_o_que_proteger()
    {
        var ex = Assert.Throws<ArgumentException>(
            () => ProtectionPlanner.Planejar(new ProtectionOptions()));

        Assert.Contains("Sem senha", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Quarenta_bits_e_recusado()
    {
        var ex = Assert.Throws<ArgumentException>(
            () => ProtectionPlanner.Planejar(new ProtectionOptions(SenhaAbertura, Bits: 40)));

        Assert.Contains("40 bits", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void So_senha_de_abertura_recebe_a_mesma_de_permissao()
    {
        // O ponto desta sessão: JAMAIS --allow-insecure. Medido no qpdf 12.4.1,
        // essa flag produz um PDF que descreve R=6/AESv3 e abre sem pedir senha
        // nenhuma — proteção de fachada. Sem senha de permissão, a dela passa a
        // ser a mesma de abertura, e o arquivo é protegido de verdade.
        var plano = ProtectionPlanner.Planejar(new ProtectionOptions(SenhaAbertura));

        Assert.Equal(SenhaAbertura, plano.SenhaProprietario);
        Assert.True(plano.ExigeSenhaParaAbrir);
        Assert.DoesNotContain(
            plano.Argumentos(), a => a.Contains("allow-insecure", StringComparison.Ordinal));
    }

    [Fact]
    public void So_senha_de_permissao_avisa_que_o_arquivo_abre_livre()
    {
        var plano = ProtectionPlanner.Planejar(new ProtectionOptions(SenhaPermissao: SenhaPermissao));

        Assert.False(plano.ExigeSenhaParaAbrir);
        Assert.Contains(plano.Avisos, a => a.Contains("abre sem pedir senha", StringComparison.Ordinal));
    }

    [Fact]
    public void Somente_leitura_bloqueia_edicao_e_formulario()
    {
        var plano = ProtectionPlanner.Planejar(new ProtectionOptions(
            SenhaAbertura, Permissoes: PdfPermissions.SomenteLeitura));

        var argumentos = plano.Argumentos();

        Assert.Contains("--modify=none", argumentos);
        Assert.Contains("--form=n", argumentos);
        Assert.Contains("--extract=y", argumentos);
        Assert.Contains("--print=full", argumentos);
    }

    [Fact]
    public void Cento_e_vinte_e_oito_bits_pede_aes()
    {
        var plano = ProtectionPlanner.Planejar(
            new ProtectionOptions(SenhaAbertura, Bits: 128));

        // Sem --use-aes=y, 128 bits cai em RC4 — fraco demais para valer o nome.
        Assert.Contains("--use-aes=y", plano.Argumentos());
    }

    // ---------------------------------------------------------------- proteger

    [Fact]
    public void Proteger_com_senha_de_abertura_exige_senha_de_verdade()
    {
        var fonte = CriarPdf("proteger-fonte.pdf");
        var saida = Caminho("proteger-saida.pdf");

        var resultado = new PdfProtector().Protect(
            fonte, saida, new ProtectionOptions(SenhaAbertura, SenhaPermissao));

        Assert.True(resultado.Sucesso, resultado.Mensagem);
        Assert.True(resultado.EstadoFinal!.IsEncrypted);
        Assert.True(resultado.EstadoFinal.ExigeSenhaParaAbrir);
    }

    [Fact]
    public void Pdf_protegido_nao_abre_em_outro_leitor()
    {
        var fonte = CriarPdf("leitor-fonte.pdf");
        var saida = Caminho("leitor-saida.pdf");

        var resultado = new PdfProtector().Protect(
            fonte, saida, new ProtectionOptions(SenhaAbertura, SenhaPermissao));

        Assert.True(resultado.Sucesso, resultado.Mensagem);

        // Outra biblioteca, outro decodificador: se ela também recusa, a
        // proteção não é o nosso código se autoavaliando.
        Assert.Throws<PdfDocumentEncryptedException>(() => PdfDocument.Open(saida));
    }

    [Fact]
    public void So_senha_de_permissao_deixa_o_arquivo_abrir_livre()
    {
        var fonte = CriarPdf("permissao-fonte.pdf");
        var saida = Caminho("permissao-saida.pdf");

        var resultado = new PdfProtector().Protect(
            fonte, saida, new ProtectionOptions(SenhaPermissao: SenhaPermissao));

        Assert.True(resultado.Sucesso, resultado.Mensagem);
        Assert.True(resultado.EstadoFinal!.IsEncrypted);
        Assert.False(resultado.EstadoFinal.ExigeSenhaParaAbrir);

        using var documento = PdfDocument.Open(saida);
        Assert.Equal(1, documento.NumberOfPages);
    }

    [Fact]
    public void Proteger_nao_sobrescreve_o_original()
    {
        var fonte = CriarPdf("original.pdf");

        var resultado = new PdfProtector().Protect(
            fonte, fonte, new ProtectionOptions(SenhaAbertura));

        Assert.False(resultado.Sucesso);
        Assert.Contains("sobrescreveria", resultado.Mensagem, StringComparison.Ordinal);
        Assert.False(new PdfProtectionInspector().Inspect(fonte).IsEncrypted);
    }

    [Fact]
    public void Protecao_que_nao_protege_e_recusada()
    {
        var fonte = CriarPdf("fachada-fonte.pdf");
        var saida = Caminho("fachada-saida.pdf");

        // Inspetor que mente: diz que o arquivo gerado abre livre. É o cenário
        // que o --allow-insecure produziria. O protetor tem de recusar o
        // arquivo, e não entregar proteção de fachada.
        var protetor = new PdfProtector(inspector: new InspetorQueDizQueAbreLivre());

        var resultado = protetor.Protect(
            fonte, saida, new ProtectionOptions(SenhaAbertura, SenhaPermissao));

        Assert.False(resultado.Sucesso);
        Assert.Contains("só parece proteção", resultado.Mensagem, StringComparison.Ordinal);
        Assert.False(File.Exists(saida));
    }

    [Fact]
    public void Nenhum_temporario_fica_para_tras()
    {
        var fonte = CriarPdf("limpeza-fonte.pdf");
        var saida = Caminho("limpeza-saida.pdf");

        var resultado = new PdfProtector().Protect(
            fonte, saida, new ProtectionOptions(SenhaAbertura, SenhaPermissao));

        Assert.True(resultado.Sucesso, resultado.Mensagem);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    // -------------------------------------------------------------- desproteger

    [Fact]
    public void Proteger_e_desproteger_preservam_arquivos_vizinhos_ao_destino()
    {
        var source = CriarPdf("contrato.pdf");
        var locked = Caminho("protegido.pdf");
        var opened = Caminho("aberto.pdf");
        var neighbours = new[] { Caminho(".pdfstudio-protegido.pdf.tmp"), Caminho(".pdfstudio-aberto.pdf.tmp") };
        foreach (var path in neighbours) File.WriteAllText(path, "anotações pendentes");
        var saved = new PdfProtector().Protect(source, locked, new(SenhaAbertura, SenhaPermissao));
        Assert.True(saved.Sucesso, saved.Mensagem);
        var cleared = new PdfUnprotector().RemoverSenha(locked, opened, SenhaPermissao);
        Assert.True(cleared.Sucesso, cleared.Mensagem);
        foreach (var path in neighbours) Assert.Equal("anotações pendentes", File.ReadAllText(path));
        Assert.Equal(neighbours.Order(), Directory.GetFiles(_dir, "*.tmp").Order());
    }

    [Fact]
    public void Remover_senha_sem_informa_la_e_recusado()
    {
        var protegido = CriarProtegido("sem-senha.pdf");
        var saida = Caminho("sem-senha-saida.pdf");

        var resultado = new PdfUnprotector().RemoverSenha(protegido, saida, "   ");

        Assert.False(resultado.Sucesso);
        Assert.Contains("não", resultado.Mensagem, StringComparison.Ordinal);
        Assert.Contains("quebra", resultado.Mensagem, StringComparison.Ordinal);
        Assert.False(File.Exists(saida));
    }

    [Fact]
    public void Senha_errada_da_mensagem_clara_e_nao_toca_no_arquivo()
    {
        var protegido = CriarProtegido("errada.pdf");
        var saida = Caminho("errada-saida.pdf");
        var antes = File.ReadAllBytes(protegido);

        var resultado = new PdfUnprotector().RemoverSenha(protegido, saida, "esta-nao-e");

        Assert.False(resultado.Sucesso);
        Assert.Contains("incorreta", resultado.Mensagem, StringComparison.Ordinal);
        Assert.False(File.Exists(saida));
        Assert.Equal(antes, File.ReadAllBytes(protegido));
    }

    [Fact]
    public void Remover_senha_com_a_senha_certa_deixa_o_arquivo_livre()
    {
        var protegido = CriarProtegido("remover.pdf");
        var saida = Caminho("remover-saida.pdf");

        var resultado = new PdfUnprotector().RemoverSenha(protegido, saida, SenhaAbertura);

        Assert.True(resultado.Sucesso, resultado.Mensagem);
        Assert.False(resultado.EstadoFinal!.IsEncrypted);

        // Outra biblioteca confirmando: agora abre.
        using var documento = PdfDocument.Open(saida);
        Assert.Equal(1, documento.NumberOfPages);
    }

    [Fact]
    public void Arquivo_sem_protecao_nao_tem_senha_a_remover()
    {
        var fonte = CriarPdf("limpo.pdf");
        var saida = Caminho("limpo-saida.pdf");

        var resultado = new PdfUnprotector().RemoverSenha(fonte, saida, SenhaAbertura);

        Assert.False(resultado.Sucesso);
        Assert.Contains("não é protegido", resultado.Mensagem, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- inspeção

    [Fact]
    public void Arquivo_comum_nao_e_protegido()
    {
        var status = new PdfProtectionInspector().Inspect(CriarPdf("comum.pdf"));

        Assert.False(status.IsEncrypted);
        Assert.False(status.ExigeSenhaParaAbrir);
    }

    [Fact]
    public void Arquivo_protegido_sem_senha_diz_que_exige_senha()
    {
        // A armadilha: --show-encryption sai com código 0 tanto para "sem
        // criptografia" quanto para "senha errada". Medir o código de saída
        // diria "não é protegido" — o erro na pior direção.
        var status = new PdfProtectionInspector().Inspect(CriarProtegido("exige.pdf"));

        Assert.True(status.IsEncrypted);
        Assert.True(status.ExigeSenhaParaAbrir);
        Assert.False(status.SenhaConferiu);
    }

    [Fact]
    public void Arquivo_ilegivel_nao_vira_protegido()
    {
        // MEDIDO: o qpdf sai com 2 e NÃO escreve nada em stdout. Sem a guarda,
        // o texto vazio caía no ramo "criptografado" e o lixo era descrito como
        // "protegido, abre sem senha" — a tela pediria uma senha inexistente.
        var lixo = Caminho("lixo.pdf");
        File.WriteAllText(lixo, "isto nao e um pdf");

        var status = new PdfProtectionInspector().Inspect(lixo);

        Assert.False(status.LeituraOk);
        Assert.False(status.IsEncrypted);
        Assert.Contains("Não foi possível ler", status.Mensagem, StringComparison.Ordinal);
    }

    [Fact]
    public void Remover_senha_de_arquivo_ilegivel_nao_faz_nada()
    {
        var lixo = Caminho("lixo-remover.pdf");
        File.WriteAllText(lixo, "isto nao e um pdf");
        var saida = Caminho("lixo-remover-saida.pdf");

        var resultado = new PdfUnprotector().RemoverSenha(lixo, saida, SenhaAbertura);

        Assert.False(resultado.Sucesso);
        Assert.Contains("Não foi possível ler", resultado.Mensagem, StringComparison.Ordinal);
        Assert.False(File.Exists(saida));
    }

    [Fact]
    public void Senha_certa_confere_e_revela_se_e_de_dono()
    {
        var protegido = CriarProtegido("confere.pdf");

        var comoDono = new PdfProtectionInspector().Inspect(protegido, SenhaPermissao);
        var comoUsuario = new PdfProtectionInspector().Inspect(protegido, SenhaAbertura);

        Assert.True(comoDono.SenhaConferiu);
        Assert.True(comoDono.SenhaEhDeProprietario);
        Assert.True(comoUsuario.SenhaConferiu);
        Assert.False(comoUsuario.SenhaEhDeProprietario);
    }

    [Fact]
    public void Permissoes_escolhidas_voltam_na_leitura()
    {
        var fonte = CriarPdf("permissoes.pdf");
        var saida = Caminho("permissoes-saida.pdf");

        new PdfProtector().Protect(
            fonte, saida,
            new ProtectionOptions(
                SenhaAbertura, SenhaPermissao, Permissoes: PdfPermissions.SomenteLeitura));

        var status = new PdfProtectionInspector().Inspect(saida, SenhaPermissao);

        Assert.NotNull(status.Permissoes);
        Assert.False(status.Permissoes!.Editar);
        Assert.False(status.Permissoes.PreencherFormulario);
        Assert.True(status.Permissoes.Imprimir);
        Assert.True(status.Permissoes.Copiar);
        Assert.Equal(256, status.Bits);
    }

    // -------------------------------------------------------------- assinatura

    [Fact]
    public void Pdf_assinado_e_detectado()
    {
        var caminho = Caminho("assinado.pdf");
        File.WriteAllBytes(caminho, SyntheticPdf.BuildSignedPage());

        var info = new SignatureDetector().Detect(caminho);

        Assert.True(info.Assinado, info.Detalhe);
        Assert.Equal("DOCUMENTO ASSINADO DIGITALMENTE", info.Faixa);

        // A origem diz qual método sustenta a resposta. Se a leitura semântica
        // quebrar e o código cair na varredura de bytes, o teste continua vendo
        // "assinado" — mas perde a capacidade de enxergar assinatura dentro de
        // ObjStm, que é justamente o caso real. Por isso a origem é asserida.
        Assert.Equal("qpdf --json", info.Origem);
        Assert.Equal(1, info.CamposAssinatura);
    }

    [Fact]
    public void Pdf_comum_nao_e_assinado()
    {
        var info = new SignatureDetector().Detect(CriarPdf("sem-assinatura.pdf"));

        Assert.False(info.Assinado);
        Assert.Null(info.Faixa);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptySignatureFieldAndUnreferencedSignatureDoNotMarkDocumentAsSigned(bool useQpdf)
    {
        var path = Caminho("campo-vazio.pdf");
        var bytes = SyntheticPdf.BuildSignedPage();
        // Blank the field's value without changing offsets. The earlier signature object
        // still exists in the file but plays no part in the current document.
        var reference = "/V 6 0 R"u8;
        int offset = bytes.AsSpan().IndexOf(reference);
        Assert.True(offset >= 0);
        bytes.AsSpan(offset, reference.Length).Fill((byte)' ');
        File.WriteAllBytes(path, bytes);
        var detector = useQpdf ? new SignatureDetector() : new SignatureDetector(executablePath: Caminho("sem-qpdf.exe"));
        var info = detector.Detect(path);
        Assert.Null(info.Faixa);
        Assert.False(info.Assinado);
        Assert.Equal(useQpdf ? "qpdf --json" : "catálogo PDF", info.Origem);
        File.WriteAllBytes(path, SyntheticPdf.BuildSignedPage());
        Assert.True(detector.Detect(path).Assinado);
    }

    [Fact]
    public void Assinatura_bloqueia_edicao_ate_confirmar()
    {
        var caminho = Caminho("gate.pdf");
        File.WriteAllBytes(caminho, SyntheticPdf.BuildSignedPage());
        var info = new SignatureDetector().Detect(caminho);

        var semConfirmar = SignatureGate.Avaliar(info, usuarioConfirmou: false);
        var confirmado = SignatureGate.Avaliar(info, usuarioConfirmou: true);

        // O aviso vem ANTES: sem confirmação não edita, e o texto do aviso
        // acompanha a decisão negada (é ele que a tela mostra).
        Assert.False(semConfirmar.PodeEditar);
        Assert.NotNull(semConfirmar.Aviso);

        // Confirmar libera, mas não ressuscita a assinatura: o aviso continua.
        Assert.True(confirmado.PodeEditar);
        Assert.NotNull(confirmado.Aviso);
        Assert.Contains("invalida", confirmado.Aviso!, StringComparison.Ordinal);
    }

    [Fact]
    public void Sem_assinatura_a_edicao_segue_sem_aviso()
    {
        var decisao = SignatureGate.Avaliar(
            new SignatureDetector().Detect(CriarPdf("livre.pdf")), usuarioConfirmou: false);

        Assert.True(decisao.PodeEditar);
        Assert.Null(decisao.Aviso);
    }

    // --------------------------------------------------------------------- log

    [Fact]
    public void Nenhuma_senha_aparece_no_log()
    {
        var linhas = new List<string>();
        var audit = new SecurityAudit(linhas.Add);
        var fonte = CriarPdf("log.pdf");
        var saida = Caminho("log-saida.pdf");

        var protetor = new PdfProtector(audit: audit);
        var resultado = protetor.Protect(
            fonte, saida, new ProtectionOptions(SenhaAbertura, SenhaPermissao));

        Assert.True(resultado.Sucesso, resultado.Mensagem);
        Assert.NotEmpty(linhas);

        foreach (var linha in linhas)
        {
            Assert.False(
                SecretRedactor.ContemSegredo(linha, SenhaAbertura),
                $"A senha de abertura vazou para o log: {linha}");
            Assert.False(
                SecretRedactor.ContemSegredo(linha, SenhaPermissao),
                $"A senha de permissão vazou para o log: {linha}");
        }
    }

    [Fact]
    public void Remover_senha_tambem_nao_vaza_no_log()
    {
        var linhas = new List<string>();
        var audit = new SecurityAudit(linhas.Add);
        var protegido = CriarProtegido("log-remover.pdf");
        var saida = Caminho("log-remover-saida.pdf");

        var resultado = new PdfUnprotector(audit: audit)
            .RemoverSenha(protegido, saida, SenhaAbertura);

        Assert.True(resultado.Sucesso, resultado.Mensagem);
        Assert.NotEmpty(linhas);
        Assert.All(linhas, linha =>
            Assert.False(SecretRedactor.ContemSegredo(linha, SenhaAbertura)));
    }

    // ------------------------------------------------------------------ apoio

    /// <summary>Um PDF válido de uma página, para servir de origem.</summary>
    /// <param name="nome">Nome do arquivo.</param>
    /// <returns>Caminho completo.</returns>
    private string CriarPdf(string nome)
    {
        var caminho = Caminho(nome);
        File.WriteAllBytes(caminho, SyntheticPdf.BuildBlankPage());
        return caminho;
    }

    /// <summary>
    /// Um PDF já protegido, montado pelo <see cref="PdfProtector"/> — e por isso
    /// conferido: o protetor recusa entregar arquivo que abra sem senha, então
    /// a fixture só existe se a proteção for real.
    /// </summary>
    /// <param name="nome">Nome do arquivo.</param>
    /// <returns>Caminho do PDF protegido.</returns>
    private string CriarProtegido(string nome)
    {
        var fonte = CriarPdf("origem-" + nome);
        var saida = Caminho("protegido-" + nome);

        var resultado = new PdfProtector().Protect(
            fonte, saida, new ProtectionOptions(SenhaAbertura, SenhaPermissao));

        Assert.True(resultado.Sucesso, resultado.Mensagem);
        Assert.True(resultado.EstadoFinal!.ExigeSenhaParaAbrir);
        return saida;
    }

    private string Caminho(string nome) => Path.Combine(_dir, nome);

    /// <summary>
    /// Inspetor que sempre responde "abre livre": serve para provar que o
    /// protetor confere o resultado em vez de confiar no próprio comando.
    /// </summary>
    private sealed class InspetorQueDizQueAbreLivre : IProtectionInspector
    {
        public bool IsAvailable => true;

        public ProtectionStatus Inspect(string pdfPath, string? senha = null) =>
            new(pdfPath, true, false, true, false, 256, 6, "AESv3", null, "abre livre");
    }
}
