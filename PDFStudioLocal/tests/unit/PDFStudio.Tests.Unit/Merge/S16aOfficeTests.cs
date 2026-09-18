using System.Diagnostics;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using PDFStudio.Office;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Merge;

/// <summary>
/// S16a — conversor Office → PDF pelo LibreOffice headless.
/// </summary>
/// <remarks>
/// <para>
/// Duas camadas, de propósito. A <b>pura</b> (linha de comando, extensões,
/// ruído do stderr, precedência da variável de ambiente) roda em qualquer
/// máquina, porque não abre processo: é onde moram as decisões que erramos
/// escrevendo e que nenhuma conversão bem-sucedida pegaria. A de
/// <b>integração</b> roda só onde o LibreOffice existe (ver
/// <see cref="LibreOfficeFactAttribute"/>) e é a que fecha a primeira linha do
/// DoD.
/// </para>
/// <para>
/// <b>O filtro é do LibreOffice, não nosso.</b> <c>--convert-to pdf</c> sobre
/// um <c>.docx</c> sai pelo <c>writer_pdf_Export</c>, sobre <c>.xlsx</c> pelo
/// <c>calc_pdf_Export</c> e sobre <c>.pptx</c> pelo <c>impress_pdf_Export</c>.
/// Não há filtro a escolher — o que significa que a única coisa que se pode
/// errar aqui é a <i>invocação</i>, e é ela que estes testes medem.
/// </para>
/// </remarks>
public class S16aOfficeTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), $"s16a-{Guid.NewGuid():N}")).FullName;

    private static string CorpusOffice(string nome) =>
        Path.Combine(AnalysisTestSupport.RepoRoot, "tests", "corpus", "office", nome);

    // ==================================================================
    //  Linha de comando — puro, roda em qualquer máquina
    // ==================================================================

    [Fact]
    public void BuildArguments_monta_a_invocacao_headless_na_ordem_exigida()
    {
        const string fonte = @"C:\entrada\nota.docx";
        const string saida = @"C:\saida";
        const string perfil = @"C:\perfil";

        var args = LibreOfficeConverter.BuildArguments(fonte, saida, perfil);
        output.WriteLine(string.Join(" ", args));

        Assert.Equal(10, args.Count);

        // -env:UserInstallation tem de vir ANTES das demais opções.
        Assert.StartsWith("-env:UserInstallation=", args[0], StringComparison.Ordinal);
        Assert.Contains("file:///", args[0], StringComparison.Ordinal);
        Assert.Equal("--headless", args[1]);
        Assert.Equal("--norestore", args[2]);
        Assert.Equal("--nolockcheck", args[3]);

        // --convert-to e "pdf" são DOIS argumentos, não "--convert-to=pdf".
        Assert.Equal("--convert-to", args[5]);
        Assert.Equal("pdf", args[6]);
        Assert.DoesNotContain(args, a => a.StartsWith("--convert-to=", StringComparison.Ordinal));

        Assert.Equal("--outdir", args[7]);
        Assert.Equal(saida, args[8]);

        // Controle positivo: a entrada é o ÚLTIMO argumento. Se a lista viesse
        // vazia ou truncada, o teste de "não contém endereço de rede" passaria
        // por vacuidade.
        Assert.Equal(fonte, args[9]);
    }

    /// <summary>
    /// DoD: "nenhuma conversão depende de internet". O que dá para garantir
    /// <b>aqui</b> é que nada de remoto entra na linha de comando.
    /// </summary>
    [Fact]
    public void BuildArguments_nao_contem_endereco_de_rede()
    {
        var args = LibreOfficeConverter.BuildArguments(
            @"C:\in\nota.docx", @"C:\out", @"C:\perfil");

        // O único "esquema" permitido é o file:/// do perfil privado, que é
        // local.
        var suspeitos = args.Where(EhEnderecoDeRede).ToList();
        Assert.Empty(suspeitos);

        // Controle positivo: o filtro pega uma URL quando ela existe de verdade
        // — senão "não achei nenhuma" não provaria nada.
        var comUrl = LibreOfficeConverter.BuildArguments(
            "http://exemplo.com/doc.docx", @"C:\out", @"C:\perfil");
        Assert.Single(comUrl, EhEnderecoDeRede);
    }

    private static bool EhEnderecoDeRede(string argumento)
    {
        if (!argumento.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        return !argumento.StartsWith("-env:UserInstallation=file:///", StringComparison.Ordinal);
    }

    [Fact]
    public void PrimeiraLinhaUtil_devolve_o_erro_real_e_descarta_o_ruido_do_python()
    {
        const string ruido = "Could not find platform independent libraries <prefix>";
        const string erro = "Error: Source file could not be loaded";

        // Ruído + erro: o erro aparece.
        Assert.Equal(erro, LibreOfficeConverter.PrimeiraLinhaUtil(ruido + "\n" + erro));

        // Só ruído: não há erro útil. Devolver o ruído mandaria o usuário caçar
        // um problema que não existe.
        Assert.Equal(string.Empty, LibreOfficeConverter.PrimeiraLinhaUtil(ruido));

        // Sem ruído: a primeira linha, pura.
        Assert.Equal("boom", LibreOfficeConverter.PrimeiraLinhaUtil("boom"));

        // Vazio: vazio.
        Assert.Equal(string.Empty, LibreOfficeConverter.PrimeiraLinhaUtil(string.Empty));
    }

    [Fact]
    public void Extensoes_validadas_sao_apenas_docx_xlsx_e_pptx()
    {
        var conversor = new LibreOfficeConverter(null, TimeSpan.FromSeconds(1));

        Assert.Equal(
            new[] { ".docx", ".pptx", ".xlsx" },
            conversor.SupportedExtensions.OrderBy(e => e, StringComparer.Ordinal));

        // A comparação é sem caixa: "NOTA.DOCX" não pode ser recusado por caixa.
        Assert.True(conversor.SupportedExtensions.Contains(".DOCX"));

        // E os formatos antigos ficam de fora — a especificação da S16a proíbe
        // tentá-los nesta sessão.
        Assert.False(conversor.SupportedExtensions.Contains(".doc"));
        Assert.False(conversor.SupportedExtensions.Contains(".rtf"));

        // Sem executável: indisponível, sem versão (e sem abrir processo).
        Assert.False(conversor.IsAvailable);
        Assert.Null(conversor.Version);
    }

    [Fact]
    public void Sem_executavel_a_conversao_lanca_excecao_tipada()
    {
        var ausente = new LibreOfficeConverter(null, TimeSpan.FromSeconds(1));
        var ex = Assert.Throws<ExternalConverterUnavailableException>(
            () => ausente.ConvertToPdf("nota.docx", Path.Combine(_dir, "a.pdf")));

        output.WriteLine(ex.Message);

        // A mensagem tem de apontar a saída, não só reclamar.
        Assert.Contains("docs/INSTALACAO.md", ex.Message, StringComparison.Ordinal);

        // Caminho existe na variável mas o arquivo, não: mesma coisa.
        var fantasma = new LibreOfficeConverter(
            Path.Combine(_dir, "nao-existe", "soffice.exe"), TimeSpan.FromSeconds(1));
        Assert.False(fantasma.IsAvailable);
        Assert.Throws<ExternalConverterUnavailableException>(
            () => fantasma.ConvertToPdf("nota.docx", Path.Combine(_dir, "b.pdf")));
    }

    [Fact]
    public void ResolveExecutable_obedece_a_variavel_de_ambiente()
    {
        // Marcador no lugar do soffice.exe: só precisamos provar a precedência
        // sobre registro e pastas de programa.
        var marcador = Path.Combine(_dir, "soffice.exe");
        File.WriteAllText(marcador, "nao-e-um-executavel");

        var anterior = Environment.GetEnvironmentVariable(LibreOfficeConverter.PathEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(LibreOfficeConverter.PathEnvironmentVariable, marcador);
            Assert.Equal(marcador, LibreOfficeConverter.ResolveExecutable());

            // Caso logo FORA: a variável aponta para um caminho que não existe
            // e por isso é ignorada — não devolve o fantasma.
            Environment.SetEnvironmentVariable(
                LibreOfficeConverter.PathEnvironmentVariable,
                Path.Combine(_dir, "nao-existe", "soffice.exe"));
            Assert.NotEqual(
                Path.Combine(_dir, "nao-existe", "soffice.exe"),
                LibreOfficeConverter.ResolveExecutable());
        }
        finally
        {
            Environment.SetEnvironmentVariable(LibreOfficeConverter.PathEnvironmentVariable, anterior);
        }
    }

    // ==================================================================
    //  Integração — só onde o LibreOffice existe
    // ==================================================================

    /// <summary>
    /// DoD 1: "com LibreOffice instalado, DOCX, XLSX e PPTX convertem".
    /// </summary>
    [LibreOfficeTheory]
    [InlineData("nota.docx", "Nota fiscal", 1)]
    [InlineData("tabela.xlsx", "Produto", 1)]
    [InlineData("slide.pptx", "S16a", 1)]
    public void Office_do_corpus_converte_em_pdf_de_verdade(
        string nome, string trechoEsperado, int paginasEsperadas)
    {
        var conversor = new LibreOfficeConverter();
        var saida = Path.Combine(_dir, Path.GetFileNameWithoutExtension(nome) + ".pdf");

        var cronometro = Stopwatch.StartNew();
        var resultado = conversor.ConvertToPdf(CorpusOffice(nome), saida);
        cronometro.Stop();

        output.WriteLine($"{nome}: {cronometro.ElapsedMilliseconds} ms → {resultado.OutputPath}");
        if (resultado.StandardError.Length > 0)
        {
            output.WriteLine($"stderr: {resultado.StandardError.Trim()}");
        }

        Assert.True(resultado.Success, resultado.FailureReason);
        Assert.NotNull(resultado.OutputPath);
        Assert.True(File.Exists(resultado.OutputPath));

        // Cabeçalho de PDF: se o LibreOffice tivesse gravado um .log ou um
        // arquivo vazio, o "existe" acima passaria.
        var cabecalho = Encoding.ASCII.GetString(File.ReadAllBytes(saida), 0, 5);
        Assert.Equal("%PDF-", cabecalho);

        var paginas = new QpdfTool().PageCount(saida);
        output.WriteLine($"{nome}: {paginas} página(s), {new FileInfo(saida).Length} bytes");
        Assert.Equal(paginasEsperadas, paginas);

        // O CONTEÚDO tem de ter vindo. Um PDF em branco tem página e cabeçalho
        // e passaria em tudo acima — a lição da página branca girada da S20.
        var texto = Texto(saida);
        output.WriteLine($"texto: {texto}");
        Assert.Contains(trechoEsperado, texto, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Fora dos três formatos validados: recusa com motivo, sem invocar.
    /// </summary>
    [LibreOfficeFact]
    public void Formato_fora_dos_validados_e_recusado_com_motivo()
    {
        var conversor = new LibreOfficeConverter();
        var fonte = Path.Combine(_dir, "antigo.doc");
        File.WriteAllText(fonte, "nao importa: nem chega a ser lido");
        var saida = Path.Combine(_dir, "antigo.pdf");

        var resultado = conversor.ConvertToPdf(fonte, saida);
        output.WriteLine($"motivo: {resultado.FailureReason}");

        Assert.False(resultado.Success);
        Assert.Null(resultado.OutputPath);
        Assert.NotNull(resultado.FailureReason);
        Assert.Contains("nao foi validado", resultado.FailureReason, StringComparison.Ordinal);

        // Recusar não pode deixar um PDF pela metade.
        Assert.False(File.Exists(saida));
    }

    /// <summary>
    /// DoD 3: "timeout não deixa <c>soffice.exe</c> pendurado".
    /// </summary>
    /// <remarks>
    /// O teto é de 2 s — a conversão leva 6–11 s em regime permanente — então o
    /// estouro é certo e o <c>soffice.bin</c> já está de pé quando o kill
    /// acontece.
    /// </remarks>
    [LibreOfficeFact]
    public async Task Timeout_mata_o_processo_e_nao_deixa_soffice_pendurado()
    {
        var real = new LibreOfficeConverter();
        var conversor = new LibreOfficeConverter(real.ExecutablePath, TimeSpan.FromSeconds(2));

        var basal = ProcessosSoffice();
        var pico = basal;
        using var parar = new CancellationTokenSource();
        var amostragem = Task.Run(() =>
        {
            while (!parar.IsCancellationRequested)
            {
                pico = Math.Max(pico, ProcessosSoffice());
                Thread.Sleep(100);
            }
        });

        var saida = Path.Combine(_dir, "estourou.pdf");
        var excecao = Assert.Throws<TimeoutException>(
            () => conversor.ConvertToPdf(CorpusOffice("nota.docx"), saida));

        parar.Cancel();
        await amostragem;

        output.WriteLine($"timeout: {excecao.Message}");
        output.WriteLine($"soffice: basal={basal} pico={pico}");

        // Controle positivo: o processo SUBIU de verdade. Sem isso, um kill que
        // não alcançasse o soffice.bin passaria por vacuidade — o teste diria
        // "não ficou pendurado" de um processo que nunca existiu.
        Assert.True(pico > basal, $"o soffice deveria ter subido (pico={pico}, basal={basal})");

        // Estourar o teto não pode deixar um PDF pela metade.
        Assert.False(File.Exists(saida));

        // O orçamento é CURTO de propósito, e é ele que faz o teste valer.
        // Sem o kill, o soffice abandonado terminaria a conversão sozinho
        // (~6–11 s medidos) e só então sairia: com um orçamento de 20 s, o
        // mutante M04 (KillQuietly removido) passava por vacuidade — o processo
        // "não ficou pendurado" porque completou o trabalho. Matar é o que faz
        // a contagem voltar ao basal em milissegundos, não em segundos.
        var espera = Stopwatch.StartNew();
        var depois = EsperarVoltarAoBasal(basal, TimeSpan.FromSeconds(3));
        espera.Stop();

        output.WriteLine($"soffice depois={depois} (basal={basal}) em {espera.ElapsedMilliseconds} ms");
        Assert.Equal(basal, depois);
    }

    /// <summary>
    /// DoD 4: "nenhuma conversão depende de internet".
    /// </summary>
    /// <remarks>
    /// Trip-wire, não firewall: apontamos todo proxy conhecido para uma porta
    /// fechada. Se o LibreOffice tentasse buscar algo na rede (modelo,
    /// atualização, fonte remota), sairia por aqui e a conversão falharia.
    /// </remarks>
    [LibreOfficeFact]
    public void Conversao_nao_depende_de_rede()
    {
        const string buraco = "http://127.0.0.1:9";
        string[] nomes =
        [
            "http_proxy", "https_proxy", "all_proxy", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY",
        ];
        var anteriores = nomes.ToDictionary(n => n, n => Environment.GetEnvironmentVariable(n));

        var real = new LibreOfficeConverter();
        var conversor = new LibreOfficeConverter(real.ExecutablePath, TimeSpan.FromSeconds(120));
        var saida = Path.Combine(_dir, "sem-rede.pdf");

        ExternalConversionResult resultado;
        try
        {
            foreach (var nome in nomes)
            {
                Environment.SetEnvironmentVariable(nome, buraco);
            }

            resultado = conversor.ConvertToPdf(CorpusOffice("nota.docx"), saida);
        }
        finally
        {
            foreach (var nome in nomes)
            {
                Environment.SetEnvironmentVariable(nome, anteriores[nome]);
            }
        }

        output.WriteLine($"sem rede: sucesso={resultado.Success}, motivo={resultado.FailureReason}");
        Assert.True(resultado.Success, resultado.FailureReason);
        Assert.True(new QpdfTool().PageCount(saida) >= 1);
    }

    /// <summary>
    /// DoD 1, segunda metade: os Office convertidos <b>entram no merge</b>.
    /// </summary>
    [LibreOfficeFact]
    public async Task Merge_com_docx_inclui_as_paginas_do_office()
    {
        var qpdf = new QpdfTool();
        var pdfDoCorpus = AnalysisTestSupport.CorpusPath("real-02-word.pdf");
        var paginasDoPdf = qpdf.PageCount(pdfDoCorpus);

        var itens = new[]
        {
            new MergeItem { Path = pdfDoCorpus, Kind = MergeItemKind.Pdf },
            new MergeItem { Path = CorpusOffice("nota.docx"), Kind = MergeItemKind.Office },
        };

        var saida = Path.Combine(_dir, "mesclado.pdf");
        var relatorio = await new MergePipeline(qpdf, new LibreOfficeConverter())
            .RunAsync(itens, saida, MergeOptions.A4);

        output.WriteLine(relatorio.ToDisplayText());

        Assert.False(relatorio.HasFailures, relatorio.ToDisplayText());
        Assert.True(File.Exists(saida));
        Assert.Equal(paginasDoPdf + 1, relatorio.PageCount);

        // O texto do DOCX está no resultado: não basta o merge ter rodado.
        Assert.Contains("Nota fiscal", Texto(saida), StringComparison.OrdinalIgnoreCase);
    }

    // ==================================================================
    //  Apoio
    // ==================================================================

    private static string Texto(string pdf)
    {
        using var documento = PdfDocument.Open(pdf);
        return string.Concat(documento.GetPages().Select(p => p.Text))
            .Replace("\r", " ")
            .Replace("\n", " ");
    }

    private static int ProcessosSoffice()
    {
        var processos = Process.GetProcesses();
        try
        {
            return processos.Count(p =>
                p.ProcessName.StartsWith("soffice", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            foreach (var processo in processos)
            {
                processo.Dispose();
            }
        }
    }

    private static int EsperarVoltarAoBasal(int basal, TimeSpan teto)
    {
        var limite = DateTime.UtcNow + teto;
        var atual = ProcessosSoffice();
        while (atual > basal && DateTime.UtcNow < limite)
        {
            Thread.Sleep(250);
            atual = ProcessosSoffice();
        }

        return atual;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temporário: não derruba a suíte.
        }
    }
}
