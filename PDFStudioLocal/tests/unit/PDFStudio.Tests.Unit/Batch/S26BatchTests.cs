using PDFStudio.Batch;
using PDFStudio.Compression;
using PDFStudio.Tests.Unit.Support;
using Xunit;

namespace PDFStudio.Tests.Unit.Batch;

/// <summary>
/// S26 — a engrenagem do lote: o que entra, para onde vai a saída e o que
/// sobra quando algo falha ou o usuário cancela.
/// </summary>
public sealed class S26BatchTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s26-batch-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temporario de teste: nao vale derrubar a suite por isso.
        }
    }

    // ------------------------------------------------------------ planejador

    [Fact]
    public void Sem_pasta_de_saida_a_saida_nunca_e_o_original()
    {
        var fonte = CriarPdf("a.pdf");

        var plano = BatchPlanner.Plan([fonte], BatchOperation.Comprimir);

        var item = Assert.Single(plano.Items);
        Assert.NotEqual(fonte, item.OutputPath);
        Assert.EndsWith("-comprimido.pdf", item.OutputPath);
    }

    [Fact]
    public void Pasta_de_saida_igual_a_de_origem_e_recusada()
    {
        var fonte = CriarPdf("b.pdf");

        // A saida cairia exatamente em cima do original: recusar e a unica
        // saida segura. "Comprimir" nao pode virar "perder o original".
        var plano = BatchPlanner.Plan([fonte], BatchOperation.Comprimir, _dir);

        Assert.Empty(plano.Items);
        Assert.Contains(plano.Skipped, s => s.Motivo.Contains("sobrescreveria"));
    }

    [Fact]
    public void Arquivo_repetido_entra_uma_so_vez()
    {
        var fonte = CriarPdf("c.pdf");

        var plano = BatchPlanner.Plan([fonte, fonte], BatchOperation.Ocr);

        Assert.Single(plano.Items);
        Assert.Contains(plano.Skipped, s => s.Motivo.Contains("já está no lote"));
    }

    [Fact]
    public void O_que_nao_e_pdf_fica_de_fora_com_motivo()
    {
        var texto = Path.Combine(_dir, "nota.txt");
        File.WriteAllText(texto, "oi");

        var plano = BatchPlanner.Plan([texto], BatchOperation.Comprimir);

        Assert.Empty(plano.Items);
        Assert.Contains(plano.Skipped, s => s.Motivo.Contains("não é um PDF"));
    }

    // --------------------------------------------------------------- execução

    [Fact]
    public async Task Falha_de_um_item_nao_aborta_o_lote()
    {
        var fontes = new[] { CriarPdf("d1.pdf"), CriarPdf("d2.pdf"), CriarPdf("d3.pdf") };
        var plano = BatchPlanner.Plan(fontes, BatchOperation.Comprimir,
            Path.Combine(_dir, "fora"));

        var relatorio = await BatchRunner.RunAsync(plano.Items, (item, temporario, ct) =>
        {
            if (item.SourcePath.EndsWith("d2.pdf", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("PDF protegido");
            }

            File.WriteAllText(temporario, "ok");
            return Task.CompletedTask;
        });

        Assert.Equal(2, relatorio.Concluidos);
        var falha = Assert.Single(relatorio.Falhas);
        Assert.Contains("PDF protegido", falha.Motivo);
        Assert.False(relatorio.Ok);
    }

    /// <summary>
    /// Cancelar no meio não pode deixar um PDF pela metade no lugar do
    /// resultado: é o item do DoD. A prova é que a SAÍDA não existe — o que
    /// sobra é temporário, e temporário o runner apaga.
    /// </summary>
    [Fact]
    public async Task Cancelar_no_meio_nao_deixa_arquivo_pela_metade()
    {
        var fontes = Enumerable.Range(0, 6).Select(i => CriarPdf($"e{i}.pdf")).ToList();
        var plano = BatchPlanner.Plan(fontes, BatchOperation.Comprimir,
            Path.Combine(_dir, "cancelado"));

        using var cts = new CancellationTokenSource();
        var comecou = 0;

        var relatorio = await BatchRunner.RunAsync(
            plano.Items,
            (item, temporario, ct) =>
            {
                // Escreve PELA METADE e so depois completa: e o cenario que
                // corromperia arquivo se a operacao escrevesse direto na saida.
                File.WriteAllText(temporario, "metade");
                if (Interlocked.Increment(ref comecou) == 2)
                {
                    cts.Cancel();
                }

                ct.ThrowIfCancellationRequested();
                File.WriteAllText(temporario, "completo");
                return Task.CompletedTask;
            },
            new BatchOptions(Parallelism: 1),
            ct: cts.Token);

        Assert.True(relatorio.Cancelado);

        // O que estiver no disco tem de estar COMPLETO. O item interrompido
        // nao pode ter deixado "metade" em lugar nenhum — foi para o temporario,
        // e o temporario foi apagado.
        foreach (var item in plano.Items)
        {
            if (!File.Exists(item.OutputPath))
            {
                continue;
            }

            Assert.Equal("completo", File.ReadAllText(item.OutputPath));
        }

        // E algum item tem de ter ficado sem saída: foi o cancelado.
        Assert.Contains(plano.Items, i => !File.Exists(i.OutputPath));

        // Cancelar tambem nao pode deixar LIXO: o temporario do item morto
        // tem de sair. Sem esta guarda, cem cancelamentos espalham cem
        // `*.tmp` na pasta de saida do usuario.
        var saida = Path.Combine(_dir, "cancelado");
        Assert.Empty(Directory.GetFiles(saida, "*.tmp"));
    }

    [Fact]
    public async Task Paralelismo_respeita_o_limite()
    {
        const int limite = 2;

        var fontes = Enumerable.Range(0, 6).Select(i => CriarPdf($"f{i}.pdf")).ToList();
        var plano = BatchPlanner.Plan(fontes, BatchOperation.Comprimir,
            Path.Combine(_dir, "paralelo"));

        var emVoo = 0;
        var pico = 0;

        // O PORTÃO existe para o teste não depender de sorte de escalonamento.
        //
        // A operação antiga era instantânea (escrevia o arquivo e retornava), e
        // então "dois em voo ao mesmo tempo" era um acidente: quando o
        // escalonador não sobrepunha, o teste ficava vermelho sozinho — medido,
        // uma vez em 1206 execuções. Aqui o item SEGURA até o segundo chegar:
        // com paralelismo 2 a sobreposição é forçada, e com paralelismo 1 ela é
        // impossível — que é exatamente o que a mutação W07 não pode disfarçar.
        var portao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await BatchRunner.RunAsync(
            plano.Items,
            async (item, temporario, ct) =>
            {
                var agora = Interlocked.Increment(ref emVoo);
                InterlockedMax(ref pico, agora);

                // O finally NAO e higiene: sem ele, o item que estoura o tempo
                // limite sai sem decrementar, o contador fica vazado em 1 e
                // TODO item seguinte ve 2 em voo — o teste passava medindo o
                // proprio vazamento. Foi assim que a mutacao W07 sobreviveu na
                // primeira versao deste portao.
                try
                {
                    if (agora >= limite)
                    {
                        portao.TrySetResult();
                    }

                    // 1,5 s: com paralelismo 1 o portão nunca abre e cada item
                    // paga o tempo limite. O custo de medir a coisa errada fica
                    // no mutante, não na suíte normal (onde o portão abre em
                    // microssegundos).
                    await portao.Task.WaitAsync(TimeSpan.FromMilliseconds(1500), ct);

                    File.WriteAllText(temporario, "ok");
                }
                finally
                {
                    Interlocked.Decrement(ref emVoo);
                }
            },
            new BatchOptions(Parallelism: limite));

        Assert.True(pico <= limite, $"o pico foi {pico} com paralelismo {limite}");
        Assert.True(pico >= limite, $"com paralelismo {limite} a sobreposição nunca aconteceu");
    }

    /// <summary>
    /// O item do DoD: "100 PDFs comprimidos em lote com progresso e relatório".
    /// </summary>
    [Fact]
    public async Task Cem_pdfs_comprimidos_em_lote_com_progresso_e_relatorio()
    {
        const int quantidade = 100;

        var fontes = new List<string>(quantidade);
        for (var i = 0; i < quantidade; i++)
        {
            var caminho = Path.Combine(_dir, $"lote{i:000}.pdf");
            File.WriteAllBytes(caminho, SyntheticPdf.BuildBlankPage());
            fontes.Add(caminho);
        }

        var plano = BatchPlanner.Plan(fontes, BatchOperation.Comprimir,
            Path.Combine(_dir, "saida"));

        Assert.Equal(quantidade, plano.Items.Count);

        var progressos = new List<int>();
        var trava = new object();

        var relatorio = await BatchRunner.RunAsync(
            plano.Items,
            BatchOperations.Comprimir(CompressionProfile.Balanced, compact: true),
            progress: new Progress<BatchProgress>(p =>
            {
                lock (trava)
                {
                    progressos.Add(p.Concluidas);
                }
            }));

        // O relatorio e o que o usuario ve no fim: tem de bater com a entrada.
        Assert.True(relatorio.Ok, $"falhas: {relatorio.Falhas.Count}");
        Assert.Equal(quantidade, relatorio.Concluidos);

        // E a saida tem de existir para todos — inclusive porque o runner promete
        // nao sobrescrever a origem.
        Assert.All(plano.Items, i => Assert.True(File.Exists(i.OutputPath)));
        Assert.All(fontes, f => Assert.True(File.Exists(f)));

        // Progresso: tem de ter chegado ao fim e de ter passado por todos.
        Assert.Equal(quantidade, progressos.Max());
    }

    // --------------------------------------------------------------- catálogo

    /// <summary>
    /// A tela só pode oferecer o que o lote executa. Oferecer uma operação que
    /// falha em <b>todos</b> os arquivos é pior que não oferecê-la: o relatório
    /// final culpa os PDFs por uma falta que é do programa.
    /// </summary>
    [Fact]
    public void Catalogo_oferece_exatamente_as_operacoes_que_o_lote_executa()
    {
        var disponiveis = BatchCatalog.Todas
            .Where(i => i.Disponivel)
            .Select(i => i.Operacao)
            .ToList();

        Assert.Equal(Enum.GetValues<BatchOperation>().Order(), disponiveis.Order());
    }

    [Fact]
    public void Planejador_preserva_saidas_existentes_e_arquivos_com_mesmo_nome()
    {
        var source = CriarPdf("contrato.pdf");
        var other = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "recebidos")).FullName, "contrato.pdf");
        File.Copy(source, other);
        var dest = Directory.CreateDirectory(Path.Combine(_dir, "saida")).FullName;
        File.WriteAllText(Path.Combine(dest, "contrato.pdf"), "anterior");
        var plan = BatchPlanner.Plan([source, other], BatchOperation.Comprimir, dest);
        Assert.Equal(["contrato (2).pdf", "contrato (3).pdf"], plan.Items.Select(i => Path.GetFileName(i.OutputPath)));
        Assert.Equal("anterior", File.ReadAllText(Path.Combine(dest, "contrato.pdf")));
    }

    [Fact]
    public void Operacao_disponivel_nao_carrega_motivo_de_recusa()
    {
        Assert.All(
            BatchCatalog.Todas.Where(i => i.Disponivel),
            i => Assert.Null(i.IndisponivelPorque));
    }

    /// <summary>
    /// O sufixo é um só: o que a tela mostra é o que o planejador grava. Com
    /// duas listas, a tela prometeria "-comprimido" e o arquivo nasceria com
    /// outro nome, sem nada acusar o erro.
    /// </summary>
    [Fact]
    public void O_sufixo_que_a_tela_mostra_e_o_que_o_arquivo_recebe()
    {
        var fonte = CriarPdf("cat.pdf");

        foreach (var info in BatchCatalog.Todas.Where(i => i.Disponivel))
        {
            var plano = BatchPlanner.Plan([fonte], info.Operacao);
            var item = Assert.Single(plano.Items);
            Assert.EndsWith(info.Sufixo + (info.Operacao == BatchOperation.Converter ? ".docx" : ".pdf"), item.OutputPath);
        }
    }

    [Fact]
    public void Operacao_que_nao_existe_ainda_ganha_sufixo()
    {
        // Um cast de inteiro produz um enum fora da lista. Sufixo VAZIO faria a
        // saída cair exatamente sobre o original — o pior resultado possível, e
        // justamente o que a S26 inteira existe para impedir.
        var desconhecida = (BatchOperation)999;

        Assert.Equal("-processado", BatchCatalog.SufixoDe(desconhecida));
        Assert.Null(BatchCatalog.Obter(desconhecida));
    }

    [Fact]
    public void So_a_protecao_exige_senha()
    {
        Assert.True(BatchCatalog.ExigeSenha(BatchOperation.Proteger));

        Assert.All(
            BatchCatalog.Todas.Where(i => i.Operacao != BatchOperation.Proteger),
            i => Assert.False(BatchCatalog.ExigeSenha(i.Operacao)));
    }

    // -------------------------------------------------------------- validação

    /// <summary>
    /// Recusar antes de começar, e não durante: uma senha esquecida não gera um
    /// erro, gera <b>cem</b> erros depois de a fila inteira rodar — e o
    /// relatório final, que existe para dizer o que houve com cada PDF, vira
    /// cem linhas repetidas sobre a configuração.
    /// </summary>
    [Fact]
    public void Lote_sem_arquivo_nao_comeca()
    {
        var bloqueios = BatchValidator.Bloqueios(
            new BatchRequest(BatchOperation.Comprimir, []));

        Assert.Contains(bloqueios, b => b.Contains("ao menos um arquivo"));
    }

    [Fact]
    public void Mescla_com_uma_entrada_ausente_nao_publica_um_documento_incompleto()
    {
        var plan = BatchPlanner.Plan([CriarPdf("presente.pdf"), Path.Combine(_dir, "ausente.pdf")], BatchOperation.Mesclar);
        Assert.Empty(plan.Items);
        Assert.Contains("ausente.pdf", Assert.Single(plan.Skipped).Path);
    }

    [Fact]
    public void Proteger_sem_senha_nao_comeca()
    {
        var bloqueios = BatchValidator.Bloqueios(
            new BatchRequest(BatchOperation.Proteger, ["a.pdf"]));

        Assert.Contains(bloqueios, b => b.Contains("precisa de uma senha"));
    }

    [Fact]
    public void Senha_de_espacos_nao_e_senha()
    {
        // Passa no teste de "vazio" e o qpdf a aceitaria: o arquivo sairia com
        // aparência de protegido e uma senha que ninguém consegue digitar.
        var bloqueios = BatchValidator.Bloqueios(
            new BatchRequest(BatchOperation.Proteger, ["a.pdf"], Senha: "   "));

        Assert.Contains(bloqueios, b => b.Contains("precisa de uma senha"));
    }

    [Fact]
    public void Proteger_com_senha_esta_pronto()
    {
        var bloqueios = BatchValidator.Bloqueios(
            new BatchRequest(BatchOperation.Proteger, ["a.pdf"], Senha: "s3nh4"));

        Assert.Empty(bloqueios);
    }

    [Fact]
    public void Perfil_que_degrada_exige_confirmacao()
    {
        var semAviso = BatchValidator.Bloqueios(new BatchRequest(
            BatchOperation.Comprimir, ["a.pdf"], Perfil: CompressionProfile.Extreme));

        Assert.Contains(semAviso, b => b.Contains("degrada"));

        var comAviso = BatchValidator.Bloqueios(new BatchRequest(
            BatchOperation.Comprimir,
            ["a.pdf"],
            Perfil: CompressionProfile.Extreme,
            AvisoDeDegradacaoAceito: true));

        Assert.Empty(comAviso);
    }

    [Fact]
    public void Perfil_sem_perda_nao_pede_confirmacao()
    {
        // A confirmação é do perfil que degrada, não do lote. Pedir "aceita
        // perder qualidade?" num perfil sem perda ensina o usuário a clicar
        // "sim" sem ler — e no dia do Extreme ele clica também.
        CompressionProfile[] semPerda =
        [
            CompressionProfile.Lossless,
            CompressionProfile.HighQuality,
            CompressionProfile.Balanced,
            CompressionProfile.Compact,
        ];

        Assert.All(semPerda, perfil => Assert.Empty(BatchValidator.Bloqueios(
            new BatchRequest(BatchOperation.Comprimir, ["a.pdf"], Perfil: perfil))));
    }

    // --------------------------------------------------- ponte de proteção

    [Fact]
    public async Task Proteger_grava_a_saida_quando_a_operacao_da_certo()
    {
        var fonte = CriarPdf("p1.pdf");
        var plano = BatchPlanner.Plan([fonte], BatchOperation.Proteger,
            Path.Combine(_dir, "prot"));

        var relatorio = await BatchRunner.RunAsync(
            plano.Items,
            BatchOperations.Proteger((_, temporario, _) =>
            {
                File.WriteAllText(temporario, "protegido");
                return BatchOutcome.Ok;
            }));

        Assert.True(relatorio.Ok,
            string.Join(" | ", relatorio.Falhas.Select(f => f.Motivo)));
        Assert.Equal("protegido", File.ReadAllText(Assert.Single(plano.Items).OutputPath));
    }

    /// <summary>
    /// A recusa tem de virar <b>falha com o motivo</b>. Engoli-la daria o pior
    /// relatório possível: "100 de 100 concluídos" com zero arquivos
    /// protegidos, e o usuário descobrindo ao abrir o primeiro.
    /// </summary>
    [Fact]
    public async Task Proteger_recusado_vira_falha_com_o_motivo_da_operacao()
    {
        var fonte = CriarPdf("p2.pdf");
        var saida = Path.Combine(_dir, "prot-recusa");
        var plano = BatchPlanner.Plan([fonte], BatchOperation.Proteger, saida);

        var relatorio = await BatchRunner.RunAsync(
            plano.Items,
            BatchOperations.Proteger((_, _, _) =>
                BatchOutcome.Recusa("a senha de permissão não pode ser vazia.")));

        var falha = Assert.Single(relatorio.Falhas);
        Assert.Contains("não pode ser vazia", falha.Motivo);
        Assert.Equal(0, relatorio.Concluidos);

        // E nada pode ter ficado no lugar do resultado.
        Assert.False(File.Exists(Assert.Single(plano.Items).OutputPath));
        Assert.Empty(Directory.GetFiles(saida, "*.tmp"));
    }

    [Fact]
    public async Task Proteger_recusado_sem_motivo_ainda_explica_alguma_coisa()
    {
        // Uma recusa muda não pode virar uma falha muda: o relatório é a única
        // coisa que o usuário tem para decidir o que fazer com os arquivos.
        var fonte = CriarPdf("p3.pdf");
        var plano = BatchPlanner.Plan([fonte], BatchOperation.Proteger,
            Path.Combine(_dir, "prot-mudo"));

        var relatorio = await BatchRunner.RunAsync(
            plano.Items,
            BatchOperations.Proteger((_, _, _) => BatchOutcome.Recusa(null!)));

        var falha = Assert.Single(relatorio.Falhas);
        Assert.Contains("não disse por quê", falha.Motivo);
    }

    [Fact]
    public async Task Proteger_entrega_a_ORIGEM_a_operacao()
    {
        // Se a ponte passasse a saída, a operação leria um arquivo que ainda não
        // existe — e o lote protegeria o nada, relatando sucesso.
        var fonte = CriarPdf("p4.pdf");
        var plano = BatchPlanner.Plan([fonte], BatchOperation.Proteger,
            Path.Combine(_dir, "prot-origem"));

        string? recebida = null;
        var relatorio = await BatchRunner.RunAsync(
            plano.Items,
            BatchOperations.Proteger((origem, temporario, _) =>
            {
                recebida = origem;
                File.WriteAllText(temporario, "ok");
                return BatchOutcome.Ok;
            }));

        Assert.True(relatorio.Ok);
        Assert.Equal(fonte, recebida);
        Assert.NotEqual(Assert.Single(plano.Items).OutputPath, recebida);
    }

    // ------------------------------------------------------------ pasta e relatório

    /// <summary>
    /// Arrastar uma pasta é a forma normal de usar um lote: ninguém escolhe
    /// cem arquivos um a um no diálogo.
    /// </summary>
    [Fact]
    public void Pasta_vira_a_lista_dos_pdfs_de_dentro()
    {
        var pasta = Path.Combine(_dir, "lote-entrada");
        Directory.CreateDirectory(pasta);
        CriarPdfEm(pasta, "um.pdf");
        CriarPdfEm(pasta, "dois.pdf");
        File.WriteAllText(Path.Combine(pasta, "leiame.txt"), "não é PDF");

        var plano = BatchPlanner.Plan([pasta], BatchOperation.Comprimir,
            Path.Combine(_dir, "saida-pasta"));

        Assert.Equal(2, plano.Items.Count);
        Assert.All(plano.Items, i => Assert.EndsWith(".pdf", i.OutputPath));
    }

    [Fact]
    public void Pasta_sem_pdf_diz_que_nao_tem_pdf()
    {
        // Silêncio aqui seria o usuário arrastando a pasta certa e não vendo
        // nada acontecer, sem saber se o programa travou.
        var pasta = Path.Combine(_dir, "pasta-vazia");
        Directory.CreateDirectory(pasta);
        File.WriteAllText(Path.Combine(pasta, "leiame.txt"), "oi");

        var plano = BatchPlanner.Plan([pasta], BatchOperation.Comprimir);

        Assert.Empty(plano.Items);
        var recusada = Assert.Single(plano.Skipped);
        Assert.Contains("não tem nenhum PDF", recusada.Motivo);
    }

    /// <summary>
    /// Um nível só. Arrastar "Documentos" não pode trazer o disco inteiro: a
    /// primeira coisa que o usuário veria seria uma barra de progresso de horas
    /// que ele não pediu.
    /// </summary>
    [Fact]
    public void Pasta_traz_so_o_nivel_de_cima()
    {
        var pasta = Path.Combine(_dir, "pasta-com-fundo");
        var fundo = Path.Combine(pasta, "sub");
        Directory.CreateDirectory(fundo);
        CriarPdfEm(pasta, "de-cima.pdf");
        CriarPdfEm(fundo, "do-fundo.pdf");

        var plano = BatchPlanner.Plan([pasta], BatchOperation.Comprimir,
            Path.Combine(_dir, "saida-nivel"));

        var item = Assert.Single(plano.Items);
        Assert.EndsWith("de-cima.pdf", item.SourcePath);
    }

    [Fact]
    public void Relatorio_nomeia_cada_falha_com_o_motivo()
    {
        // "2 falha(s)" não é um relatório. Num lote de cem, o usuário precisa
        // saber QUAIS dois e POR QUÊ para decidir o que fazer com eles.
        var relatorio = new BatchReport(
            98,
            [("/lugar/a.pdf", "PDF protegido"), ("/lugar/b.pdf", "arquivo truncado")],
            Cancelado: false);

        var texto = relatorio.ToDisplayText();

        Assert.Contains("98 arquivo(s) concluído(s)", texto);
        Assert.Contains("2 falha(s)", texto);
        Assert.Contains("a.pdf", texto);
        Assert.Contains("PDF protegido", texto);
        Assert.Contains("b.pdf", texto);
        Assert.Contains("arquivo truncado", texto);
        Assert.DoesNotContain("Cancelado", texto);
    }

    [Fact]
    public void Relatorio_de_sucesso_nao_inventa_falha()
    {
        var texto = new BatchReport(100, [], Cancelado: false).ToDisplayText();

        Assert.Contains("100 arquivo(s) concluído(s)", texto);
        Assert.DoesNotContain("falha", texto);
    }

    [Fact]
    public void Relatorio_de_cancelado_diz_o_que_aconteceu_com_os_arquivos()
    {
        // Dizer "cancelado" não basta: o usuário precisa saber se o que não
        // aparece na lista ficou pela metade no disco.
        var texto = new BatchReport(3, [], Cancelado: true).ToDisplayText();

        Assert.Contains("Cancelado", texto);
        Assert.Contains("não foram gravados", texto);
        Assert.Contains("pela metade", texto);
    }

    /// <summary>
    /// O que não entrou no lote também é resultado. Se o programa só disser
    /// "97 de 97 concluídos", o usuário vai acreditar que o <c>.docx</c> que ele
    /// arrastou no meio da pasta entrou — e descobrir o contrário quando
    /// precisar dele.
    /// </summary>
    [Fact]
    public void Plano_diz_quais_arquivos_ficaram_de_fora()
    {
        var texto = new BatchPlan(
            [],
            [("/lugar/a.pdf", "não é um PDF."), ("/lugar/b.pdf", "já está no lote.")])
            .ToDisplayText();

        Assert.Contains("2 arquivo(s) ficaram de fora", texto);
        Assert.Contains("a.pdf", texto);
        Assert.Contains("não é um PDF", texto);
        Assert.Contains("b.pdf", texto);
    }

    [Fact]
    public void Plano_sem_recusa_nao_escreve_nada()
    {
        Assert.Equal(string.Empty, new BatchPlan([], []).ToDisplayText());
    }

    // ------------------------------------------------------------------ pausa

    [Fact]
    public async Task Sem_pausa_a_espera_nao_segura_ninguem()
    {
        var portao = new BatchPauseGate();

        await portao.EsperarAsync().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(portao.EstaPausado);
    }

    [Fact]
    public async Task Pausado_ninguem_passa_ate_retomar()
    {
        var portao = new BatchPauseGate();
        portao.Pausar();

        // `IsCompleted` logo apos a chamada e deterministico: `EsperarAsync` so
        // cede no primeiro `await` que realmente espera, e e justamente ele que
        // esta sendo medido. Nada aqui depende da velocidade da maquina.
        var esperando = portao.EsperarAsync();

        Assert.True(portao.EstaPausado);
        Assert.False(esperando.IsCompleted, "a espera voltou com o portão fechado");

        portao.Retomar();
        await esperando.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(portao.EstaPausado);
    }

    [Fact]
    public async Task Pausar_duas_vezes_nao_deixa_ninguem_preso()
    {
        // Dois cliques em "pausar" nao podem criar um portao novo: quem ja
        // esperava ficaria preso no antigo e o "retomar" abriria so a porta
        // nova — travamento permanente causado por um clique a mais.
        var portao = new BatchPauseGate();
        portao.Pausar();
        portao.Pausar();

        var esperando = portao.EsperarAsync();
        portao.Retomar();

        await esperando.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(portao.EstaPausado);
    }

    /// <summary>
    /// A pausa de verdade, com o runner: nenhum item começa enquanto o portão
    /// está fechado, e retomar não perde nem cancela nada.
    /// </summary>
    [Fact]
    public async Task Pausa_segura_os_itens_que_ainda_nao_comecaram()
    {
        var fontes = Enumerable.Range(0, 4).Select(i => CriarPdf($"g{i}.pdf")).ToList();
        var plano = BatchPlanner.Plan(fontes, BatchOperation.Comprimir,
            Path.Combine(_dir, "pausa"));

        var portao = new BatchPauseGate();
        var comecaram = 0;

        portao.Pausar();

        var corrida = BatchRunner.RunAsync(
            plano.Items,
            async (item, temporario, ct) =>
            {
                await portao.EsperarAsync(ct);
                Interlocked.Increment(ref comecaram);
                File.WriteAllText(temporario, "ok");
            },
            new BatchOptions(Parallelism: 2));

        // Com o portao fechado o contador TEM de ficar em zero, por mais lenta
        // que a maquina esteja — nao ha corrida aqui, so uma espera.
        await Task.Delay(150);
        Assert.Equal(0, Volatile.Read(ref comecaram));

        portao.Retomar();
        var relatorio = await corrida.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(relatorio.Ok);
        Assert.Equal(4, Volatile.Read(ref comecaram));
        Assert.All(plano.Items, i => Assert.True(File.Exists(i.OutputPath)));
    }

    private static void InterlockedMax(ref int alvo, int valor)    {
        var atual = Volatile.Read(ref alvo);
        while (valor > atual)
        {
            var visto = Interlocked.CompareExchange(ref alvo, valor, atual);
            if (visto == atual)
            {
                return;
            }

            atual = visto;
        }
    }

    private string CriarPdf(string nome)
    {
        var caminho = Path.Combine(_dir, nome);
        File.WriteAllBytes(caminho, "%PDF-1.7\n"u8.ToArray());
        return caminho;
    }

    /// <summary>
    /// O mesmo PDF de mentira, numa pasta escolhida — para os casos de pasta.
    /// </summary>
    private static string CriarPdfEm(string pasta, string nome)
    {
        var caminho = Path.Combine(pasta, nome);
        File.WriteAllBytes(caminho, "%PDF-1.7\n"u8.ToArray());
        return caminho;
    }
}
