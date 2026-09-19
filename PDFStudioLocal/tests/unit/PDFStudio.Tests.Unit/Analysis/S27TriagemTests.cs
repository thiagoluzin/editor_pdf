using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// S27 — a triagem da recomendacao de OCR: heuristica da S08 sempre; Jev
/// (System One, TypeSafe) SO na pagina ambigua e SO com adaptador configurado.
/// O transporte e um lambda gravado: nenhum teste toca na rede nem em
/// subprocesso.
/// </summary>
/// <remarks>
/// O contrato reproduzido aqui (payload e resposta) e o extraido do cliente
/// real do herdr-jev (src/triage/client.ts): <c>answers.&lt;chave&gt;.noul/.choice</c>.
/// O HTTP vive no adaptador externo (tools/jev-triage.ps1) — o nucleo fala
/// stdin/stdout JSON (padrao qpdf da S16) para respeitar o contrato §5.
/// </remarks>
public sealed class S27TriagemTests
{
    // ------------------------------------------------------------ suportes --

    /// <summary>Pagina escaneada na borda do limiar da S08 (0,80): o caso ambiguo.</summary>
    private static PageClassification ScanAmbiguo(double confianca = 0.91) => new()
    {
        PageIndex = 3,
        Kind = PageKind.Scanned,
        Confidence = confianca,
        TextBlockCount = 1,
        InvisibleTextBlockCount = 0,
        ImageCount = 1,
        ImageCoverageRatio = confianca,
        HasLargeImage = true,
        RequiresOcr = true,
        Reason = $"imagem cobre {confianca:P0} da página",
    };

    /// <summary>Resposta Jev padrao: 87% para OCR, papel scan.</summary>
    private const string RespostaJev =
        """{"answers":{"requires_ocr":{"noul":0.87},"page_role":{"choice":"scanned_document","confidence":0.91}}}""";

    private static (PageTriageService Servico, List<string> Payloads) ComResposta(
        string resposta, Func<string, CancellationToken, Task<string>>? consultar = null)
    {
        var payloads = new List<string>();
        consultar ??= (payload, _) =>
        {
            payloads.Add(payload);
            return Task.FromResult(resposta);
        };
        var servico = new PageTriageService(
            new JevOptions { Comando = ["pwsh", "-File", "jev-triage.ps1"] },
            consultar);
        return (servico, payloads);
    }

    // ------------------------------------------------------------- offline --

    [Fact]
    public async Task Sem_Adaptador_Nao_Consulta_E_Sai_Igual_A_Heuristica()
    {
        var servico = new PageTriageService(
            JevOptions.Desativado,
            (_, _) => throw new InvalidOperationException("nao deveria consultar"));

        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);

        Assert.Equal(PageKind.Scanned, decisao.Kind);
        Assert.True(decisao.RequiresOcr);
        Assert.Equal(0.91, decisao.Confidence, 5);
        Assert.Equal("heuristica", decisao.Source);
        Assert.False(decisao.JevConsultado);
    }

    [Fact]
    public async Task Pagina_Confiante_Passa_Direto_Sem_Consulta()
    {
        // Scan com cobertura 0,98: fora da faixa de ambiguidade, mesmo com o
        // adaptador ativo a rede nao e gasta para confirmar o que ja se sabe.
        var consultou = false;
        var servico = new PageTriageService(
            new JevOptions { Comando = ["pwsh"] },
            (_, _) => { consultou = true; return Task.FromResult(RespostaJev); });

        var decisao = await servico.DecidirAsync(ScanAmbiguo(0.98), CancellationToken.None);

        Assert.False(consultou);
        Assert.False(decisao.JevConsultado);
        Assert.Equal("heuristica", decisao.Source);
    }

    // ------------------------------------------------------------ consulta --

    [Fact]
    public async Task Pagina_Ambigua_Consulta_O_Jev_Com_O_Contrato_Do_Herdr()
    {
        var (servico, payloads) = ComResposta(RespostaJev);

        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);

        var payload = Assert.Single(payloads);
        // features medidas, nunca conteudo do documento.
        Assert.Contains("\"model\":\"jev-latest\"", payload);
        Assert.Contains("image_coverage=0.910", payload);
        Assert.Contains("visible_text_blocks=1", payload);
        Assert.Contains("\"noul\"", payload);
        Assert.Contains("\"criteria\"", payload);
        Assert.DoesNotContain("R$", payload);

        Assert.True(decisao.JevConsultado);
        Assert.Equal("jev", decisao.Source);
        Assert.True(decisao.RequiresOcr);
        Assert.Equal(0.87, decisao.Confidence, 5);
        Assert.Contains("scanned_document", decisao.Reason);
    }

    [Theory]
    [InlineData(0.49, false)]
    [InlineData(0.40, false)]
    [InlineData(0.87, true)]
    [InlineData(0.50, true)]
    public async Task Noul_DeCorta_A_Recomendacao(double noul, bool esperado)
    {
        var numero = noul.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var resposta =
            "{\"answers\":{\"requires_ocr\":{\"noul\":" + numero +
            "},\"page_role\":{\"choice\":\"scan_with_footer\"}}}";
        var (servico, _) = ComResposta(resposta);

        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);

        Assert.Equal(esperado, decisao.RequiresOcr);
        Assert.Equal(noul, decisao.Confidence, 5);
    }

    // ------------------------------------------------------------ fallbacks --

    [Fact]
    public async Task Adaptador_Saindo_Mal_Cai_Na_Heuristica_Sem_Lancar()
    {
        // Adaptador com erro imprime nada no stdout: resposta vazia e
        // JsonException no parse — e a heuristica segue de pe.
        var (servico, payloads) = ComResposta("");

        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);

        _ = Assert.Single(payloads); // consultou...
        Assert.Equal("heuristica", decisao.Source); // ...e manteve a S08
        Assert.True(decisao.JevConsultado);
        Assert.Contains("Jev indisponível", decisao.Reason);
        Assert.True(decisao.RequiresOcr, "a heuristica mantida decide como antes");
    }

    [Fact]
    public async Task Falha_Do_Adaptador_Cai_Na_Heuristica_Sem_Lancar()
    {
        var servico = new PageTriageService(
            new JevOptions { Comando = ["pwsh"] },
            (_, _) => throw new InvalidOperationException("adaptador quebrou"));

        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);

        Assert.Equal("heuristica", decisao.Source);
        Assert.True(decisao.JevConsultado);
        Assert.Contains("InvalidOperationException", decisao.Reason);
    }

    [Fact]
    public async Task Tempo_Limite_Cai_Na_Heuristica()
    {
        var servico = new PageTriageService(
            new JevOptions { Comando = ["pwsh"], Timeout = TimeSpan.FromMilliseconds(50) },
            async (_, token) =>
            {
                // Transporte que respeita o token: o teto da consulta chega
                // aqui como OperationCanceledException.
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                throw new InvalidOperationException("nao deveria chegar");
            });

        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);

        Assert.Equal("heuristica", decisao.Source);
        Assert.Contains("excedeu", decisao.Reason);
    }

    [Fact]
    public async Task Resposta_Malformada_Cai_Na_Heuristica()
    {
        var (servico, _) = ComResposta("""{"outra":"coisa"}""");

        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);

        Assert.Equal("heuristica", decisao.Source);
        Assert.Contains("Jev indisponível", decisao.Reason);
    }

    [Fact]
    public async Task Cancelamento_Do_Chamador_Propaga()
    {
        // Transporte que respeita o token (como o subprocesso de verdade): o
        // cancelamento do chamador interrompe a espera e o servico NAO pode
        // engolir — quem pediu para sair tem de ver o OCE.
        var servico = new PageTriageService(
            new JevOptions { Comando = ["pwsh"] },
            async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                throw new InvalidOperationException();
            });

        var cancellation = new CancellationTokenSource();
        var tarefa = servico.DecidirAsync(ScanAmbiguo(), cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tarefa);
    }

    // ----------------------------------------------------------- ambiguidade --

    [Theory]
    [InlineData(PageKind.Scanned, 0.91, true)]   // perto do limiar 0,80 da S08
    [InlineData(PageKind.Scanned, 0.65, false)]  // scan claro: cobertura baixa
    [InlineData(PageKind.Scanned, 0.98, false)]  // scan claro: cobertura alta
    [InlineData(PageKind.Digital, 0.90, true)]   // blocos mal decodificados
    [InlineData(PageKind.Digital, 1.00, false)]
    [InlineData(PageKind.Mixed, 0.91, true)]
    [InlineData(PageKind.Unknown, 0.00, true)]
    [InlineData(PageKind.Form, 1.00, false)]
    [InlineData(PageKind.Vector, 1.00, false)]
    [InlineData(PageKind.Blank, 1.00, false)]
    [InlineData(PageKind.TableHeavy, 0.92, false)]
    public void Ambiguidade_E_A_Faixa_Onde_O_Modelo_Ajuda(PageKind kind, double confianca, bool esperado)
    {
        var pagina = new PageClassification
        {
            PageIndex = 0,
            Kind = kind,
            Confidence = confianca,
        };

        Assert.Equal(esperado, PageTriageService.Ambigua(pagina));
    }

    // ------------------------------------------------------------- ambiente --

    [Fact]
    public void DoAmbiente_Sem_Comando_E_Offline()
    {
        var anterior = Environment.GetEnvironmentVariable(JevOptions.VariavelAmbienteComando);
        try
        {
            Environment.SetEnvironmentVariable(JevOptions.VariavelAmbienteComando, null);
            Assert.False(JevOptions.DoAmbiente().Ativa);

            Environment.SetEnvironmentVariable(JevOptions.VariavelAmbienteComando, "  ");
            Assert.False(JevOptions.DoAmbiente().Ativa);

            // Comando com argumentos e caminho com espaco entre aspas.
            Environment.SetEnvironmentVariable(
                JevOptions.VariavelAmbienteComando,
                "pwsh -NoProfile -File \"C:\\pasta com espaco\\jev-triage.ps1\"");
            var opcoes = JevOptions.DoAmbiente();
            Assert.True(opcoes.Ativa);
            Assert.Equal(4, opcoes.Comando.Count);
            Assert.Equal("pwsh", opcoes.Comando[0]);
            Assert.Equal("C:\\pasta com espaco\\jev-triage.ps1", opcoes.Comando[3]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(JevOptions.VariavelAmbienteComando, anterior);
        }
    }
}
