using System.Diagnostics;
using System.Globalization;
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

        // S27a (R4): a assercao do numero formatado tem de valer em QUALQUER
        // host. `Corpo` formata com InvariantCulture; sem travar a cultura do
        // teste, o mutante "cultura corrente" morre apenas em host pt-BR —
        // em en-US o ponto e o separador da cultura corrente e a assercao nao
        // distinguiria o mutante do original. Trava as DUAS culturais: os
        // formatadores async reescrevem a cultura da thread apos o `await`
        // a partir de DefaultThreadCurrentCulture.
        using var _ = SetInvariantCulture();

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
        // S27a: a MENSAGEM da falha chega ao Reason ("adaptador quebrou"),
        // nao só o tipo — diagnostico na barra, recusa explicita.
        Assert.Contains("adaptador quebrou", decisao.Reason);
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

    /// <summary>
    /// O filtro do catch não é decorativo: o cancelamento do CHAMADOR tem de
    /// atravessar e o do TETO virar fallback. Dar o filtro ao segundo catch
    /// engole o cancelamento do chamador — é a mutação U11 do leg `s27a`, e
    /// este teste é quem a mata.
    /// </summary>
    [Fact]
    public async Task O_Filtro_Do_Catch_E_Quem_Distingue_Chamador_De_Teto()
    {
        var cancelou = false;
        var servico = new PageTriageService(
            new JevOptions { Comando = ["pwsh"] },
            async (_, token) =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                }
                catch (OperationCanceledException)
                {
                    // O OCE do delay É o sinal de cancelamento: registra e
                    // deixa subir — é ele que o filtro do catch distingue.
                    cancelou = token.IsCancellationRequested;
                    throw;
                }
                throw new InvalidOperationException("nao deveria chegar");
            });

        var cancellation = new CancellationTokenSource();
        var tarefa = servico.DecidirAsync(ScanAmbiguo(), cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tarefa);
        Assert.True(cancelou);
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

    // ------------------------------------------- transporte real (S27a, R2) --

    /// <summary>Fact que só roda com um interpretador PowerShell disponível —
    /// powershell.exe (Windows PowerShell 5.1) ou pwsh (PowerShell 7+).</summary>
    /// <remarks>
    /// O DoD do transporte é um <b>processo de verdade</b>: lambda gravado não
    /// prova pipe, exit code nem kill de árvore. Sem interpretador, SKIP
    /// visível — não máscara (mesmo padrão do <c>QpdfRequiredFact</c> da S11d).
    /// </remarks>
    public sealed class PowerShellRequiredFactAttribute : FactAttribute
    {
        public PowerShellRequiredFactAttribute()
        {
            if (PowerShell is null)
            {
                Skip = "PowerShell ausente: nem powershell.exe nem pwsh no PATH";
            }
        }
    }

    /// <summary>Interpretador do transporte de teste, resolvido uma vez.</summary>
    private static readonly string? PowerShell = ResolverPowerShell();

    private static string? ResolverPowerShell()
    {
        foreach (var nome in new[] { "pwsh.exe", "powershell.exe" })
        {
            var caminho = OndeNoPath(nome);
            if (caminho is not null)
            {
                return caminho;
            }
        }

        return null;
    }

    private static string? OndeNoPath(string nome)
    {
        foreach (var pasta in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                 .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidato = Path.Combine(pasta.Trim(), nome);
                if (File.Exists(candidato))
                {
                    return candidato;
                }
            }
            catch (ArgumentException)
            {
                // Entrada malformada no PATH: ignora e segue.
            }
        }

        return null;
    }

    /// <summary>Serviço com o transporte DE PRODUÇÃO (sem lambda): a consulta
    /// vira um processo PowerShell de verdade — payload no stdin, resposta no
    /// stdout. O script ecoa o payload no stdout; o exit code é o do script.</summary>
    private PageTriageService ServicoComTransporteReal(string scriptPowerShell, TimeSpan? teto = null)
    {
        var comando = new List<string> { PowerShell! };
        comando.AddRange(["-NoProfile", "-NonInteractive", "-Command", scriptPowerShell]);
        return new PageTriageService(
            new JevOptions
            {
                Comando = comando,
                Timeout = teto ?? TimeSpan.FromSeconds(30),
            });
    }

    [PowerShellRequiredFact]
    public async Task Transporte_Real_Payload_Cruza_O_Stdin_E_A_Resposta_Sai_No_Stdout()
    {
        // O script lê o stdin INTEIRO e devolve o envelope de answers — é o
        // que o adaptador de verdade faz (lê features, responde JSON).
        var servico = ServicoComTransporteReal(
            "$p = [Console]::In.ReadToEnd(); " +
            "Write-Output ('{\"answers\":{\"requires_ocr\":{\"noul\":0.87},\"page_role\":{\"choice\":\"scanned_document\"}}}')");

        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);

        // Se o payload NÃO cruzasse o stdin, o $p do script estaria vazio — e
        // mesmo assim a resposta sairia: quem prova a escrita é o teste do
        // eco abaixo. Aqui prova-se o caminho completo: stdin → decisão.
        Assert.Equal("jev", decisao.Source);
        Assert.True(decisao.RequiresOcr);
        Assert.Equal(0.87, decisao.Confidence, 5);
    }

    [PowerShellRequiredFact]
    public async Task Transporte_Real_O_Payload_Chega_Inteiro_No_Filho()
    {
        // Eco controlado: o filho devolve o ÚLTIMO caractere do stdin dentro
        // do papel. Um payload truncado ou um stdin nunca fechado muda o papel
        // e a asserção cai — é a prova da escrita que o teste anterior não dá.
        var servico = ServicoComTransporteReal(
            "$p = [Console]::In.ReadToEnd(); " +
            "$u = if ($p.Length -gt 0) { $p[$p.Length-1] } else { 'VAZIO' }; " +
            "Write-Output ('{\"answers\":{\"requires_ocr\":{\"noul\":0.87},\"page_role\":{\"choice\":\"fim-'" +
            " + $u + '\"}}}')");

        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);

        // O payload termina em }. (O serviço fecha o stdin — sem isso, o
        // ReadToEnd do filho travaria até o teto e a decisão viraria fallback.)
        Assert.Contains("fim-}", decisao.Reason);
    }

    [PowerShellRequiredFact]
    public async Task Transporte_Real_Exit_Nao_Zero_Cai_Na_Heuristica()
    {
        // O DoD do doc dizia "exit ≠ 0 → fallback" — modo que vivia no
        // transporte real e NENHUM teste exercitava (R2 da revisão). O stdout
        // tem até uma resposta PARCIAL plausível: mesmo assim é recusa, porque
        // um processo que saiu com erro não tem voto.
        var servico = ServicoComTransporteReal(
            "Write-Output '{\"answers\":{\"requires_ocr\":{\"noul\":0.1}}}' ; " +
            "[Console]::Error.WriteLine('explodiu'); exit 3");

        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);

        Assert.Equal("heuristica", decisao.Source);
        Assert.True(decisao.RequiresOcr);
        Assert.True(decisao.JevConsultado);
        // O filho termina em milissegundos, mas num host SATURADO (suite
        // completa em paralelo) ja foi MEDIDO: a partida do PowerShell as vezes
        // estoura o teto ("excedeu") ou morre no meio da escrita ("pipe esta
        // sendo fechado" -> familia "indisponivel"). O que o teste protege:
        // NENHUM voto do Jev depois de um transporte que falhou (Source — e
        // quem mata o mutante U13) e um motivo EXPLICITO na barra. O motivo
        // especifico "saiu 3" e a garantia no caso normal.
        Assert.True(
            decisao.Reason.Contains("saiu 3") ||
            decisao.Reason.Contains("excedeu") ||
            decisao.Reason.Contains("indisponível"),
            $"fallback sem motivo claro: {decisao.Reason}");
    }

    [PowerShellRequiredFact]
    public async Task Transporte_Real_O_Teto_Mata_O_Filho_De_Verdade()
    {
        // R2: no S27 original o filho era ABANDONADO no teto — WaitForExitAsync
        // devolvia a chamada e o processo sobrevivia até o teto DELE (30 s no
        // adaptador). A lição da S16a: kill é DE ÁRVORE. O script lança um NETO
        // do mesmo executável antes de dormir — matar só o filho (Kill() sem
        // entireProcessTree) deixaria o neto órfão e a contagem não voltaria
        // ao basal. Este teste é quem mata J08/J10/J11 do leg s27.
        var servico = ServicoComTransporteReal(
            "Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 30' -WindowStyle Hidden; Start-Sleep -Seconds 30",
            teto: TimeSpan.FromMilliseconds(1200));

        var basal = ContarPowerShell();

        var comecou = Stopwatch.StartNew();
        var decisao = await servico.DecidirAsync(ScanAmbiguo(), CancellationToken.None);
        comecou.Stop();

        // ...o teto vira fallback (não exceção)...
        Assert.Equal("heuristica", decisao.Source);
        Assert.Contains("excedeu", decisao.Reason);

        // ...EM MENOS DE METADE do sono do filho (30 s): sem kill, o WaitForExit
        // do transporte continuaria agarrado ao filho até ele acordar. O teto
        // fixo de 3 s quebrou MEDIDO sob host saturado (5734 ms no final do leg
        // s27a com build escopado — mesmo padrão do BuscaEmPdfGrande,
        // PENDENCIAS 1645): o discriminador é 30 s vs «bem menos que 30 s».
        Assert.True(
            comecou.Elapsed < TimeSpan.FromSeconds(15),
            $"o teto não reclamou a espera: {comecou.ElapsedMilliseconds} ms");

        // ...e o filho MORRE: contagem volta ao basal — o controle positivo
        // da S16a. Basal pode subir na hora da partida do interpretador.
        var depois = EsperarVoltarAoBasal(basal, TimeSpan.FromSeconds(5));
        Assert.True(
            depois <= basal,
            $"o filho sobreviveu ao teto: basal={basal}, depois={depois}");
    }

    [PowerShellRequiredFact]
    public async Task CancellationImmediatelyAfterStartKillsExactlyTheCreatedProcess()
    {
        using var caller = new CancellationTokenSource();
        var service = ServicoComTransporteReal("Start-Sleep -Seconds 30");
        Process? child = null;
        service.AfterProcessStartForTest = process =>
        {
            child = Process.GetProcessById(process.Id);
            caller.Cancel();
        };
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DecidirAsync(ScanAmbiguo(), caller.Token));
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(5000), $"processo criado {child.Id} sobreviveu ao cancelamento");
        }
        finally
        {
            if (child is not null)
            {
                if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(5000); }
                child.Dispose();
            }
        }
    }

    private static int ContarPowerShell()
    {
        var nome = Path.GetFileNameWithoutExtension(PowerShell!);
        return Process.GetProcessesByName(nome).Length;
    }

    private static int EsperarVoltarAoBasal(int basal, TimeSpan teto)
    {
        var relógio = Stopwatch.StartNew();
        var atual = ContarPowerShell();
        while (atual > basal && relógio.Elapsed < teto)
        {
            Thread.Sleep(100);
            atual = ContarPowerShell();
        }

        return atual;
    }

    // ------------------------------------------------------------- cultura --

    /// <summary>
    /// Fixa cultura corrente + UI em invariante durante o teste.
    /// </summary>
    /// <remarks>
    /// <b>Trava as DUAS</b>: os formatadores async do .NET usam
    /// <c>DefaultThreadCurrentCulture</c> ao reescrever a cultura da thread
    /// depois de um <c>await</c> — só trocar <c>CurrentCulture</c> não sobrevive
    /// ao <c>await</c> que precede a asserção do payload.
    /// </remarks>
    private static IDisposable SetInvariantCulture()
    {
        var cultura = CultureInfo.CurrentCulture;
        var ui = CultureInfo.CurrentUICulture;
        var def = CultureInfo.DefaultThreadCurrentCulture;
        var defUi = CultureInfo.DefaultThreadCurrentUICulture;
        var invariante = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = invariante;
        CultureInfo.CurrentUICulture = invariante;
        CultureInfo.DefaultThreadCurrentCulture = invariante;
        CultureInfo.DefaultThreadCurrentUICulture = invariante;
        return new Devolve(cultura, ui, def, defUi);
    }

    private sealed class Devolve(
        CultureInfo cultura,
        CultureInfo ui,
        CultureInfo? def,
        CultureInfo? defUi) : IDisposable
    {
        public void Dispose()
        {
            CultureInfo.CurrentCulture = cultura;
            CultureInfo.CurrentUICulture = ui;
            CultureInfo.DefaultThreadCurrentCulture = def;
            CultureInfo.DefaultThreadCurrentUICulture = defUi;
        }
    }
}
