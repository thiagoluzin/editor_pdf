using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Gera a evidencia da S11c em <c>artifacts/analysis/s11c/</c>: os PDFs reais
/// salvos por cada caminho do painel, os PNGs antes/depois e os levantamentos
/// com os numeros.
/// </summary>
/// <remarks>
/// <para>
/// <b>A diferenca para a <see cref="S11bEvidenceTests"/>.</b> Aquela mede o
/// <i>motor</i> — recebe o <see cref="TextStyleRequest"/> pronto e verifica o
/// arquivo. Esta mede o <b>caminho do painel</b>: o estado dos tres controles
/// entra em <see cref="TextStylePlanner"/>, e o pedido que sai de la e o que vai
/// para o comando. Se o painel montasse o pedido errado, a S11b continuaria
/// verde e a interface estaria quebrada.
/// </para>
/// <para>
/// <b>Um documento real, tres promessas.</b> <c>hard-09</c> tem quatro linhas na
/// <b>mesma</b> content stream — trocar a cor de uma e o unico jeito de provar
/// que a cor <i>nao vaza</i>; e a ultima linha fica sozinha no rodape, que e o
/// que permite medir a tinta nova do reflow <b>contra uma area em branco</b>.
/// </para>
/// </remarks>
public sealed class S11cEvidenceTests
{
    private const string Arquivo = "hard-09-fontes-std14-subset.pdf";

    /// <summary>`ABCDEE+ArialMT` — o bloco do subset, caso canonico da S14.</summary>
    private const string AlvoSubset = "p0/t2";

    /// <summary>`Courier` 16 pt, ultima linha da pagina (nada abaixo dela).</summary>
    private const string AlvoReflow = "p0/t4";

    private static readonly ModelColor Vermelho = new(255, 255, 0, 0);

    // ============================== A. cor trocada pelo caminho do painel ----

    [Fact]
    public void Evidencia_Cor_Trocada_Pelo_Caminho_Do_Painel()
    {
        var directory = Pasta();
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(Arquivo));
        var page = model.Pages[0];
        var engine = new TextEngine();
        var obstacles = EditPlanBuilder.Obstacles(page);
        var alvo = Bloco(page, AlvoSubset);

        // --- O que o painel manda: os TRES controles preenchidos --------------
        //
        // E este o ponto da sessao. O usuario so mexeu na cor, mas o painel tem
        // os tres campos na tela — familia e corpo vem preenchidos com o estilo
        // corrente. Se eles entrassem no pedido, trocar a cor tambem pediria
        // reescrita de fonte.
        var previa = TextStylePlanner.Preview(
            alvo,
            family: TextStylePlanner.EffectiveFamily(alvo),
            filePath: null,
            sizePt: TextStylePlanner.EffectiveFontSize(alvo),
            fillColor: Vermelho,
            engine,
            obstacles);

        Assert.False(previa.IsNoOp);
        Assert.True(previa.CanApply, previa.Message);
        Assert.False(previa.IsRefused);
        Assert.Equal(TextEditLevel.Native, previa.Level);

        // O PEDIDO E UM DELTA. Estas quatro linhas sao a prova que sustenta a
        // sessao: sem o corte da diferenca, `FontFamily` viajaria preenchido e o
        // motor recusaria por falta de arquivo (medido: "A familia 'ArialMT' nao
        // tem arquivo localizado"), ou pior, embutiria 570 KB de fonte para
        // trocar uma cor.
        Assert.Null(previa.Request.FontFamily);
        Assert.Null(previa.Request.FontFilePath);
        Assert.Null(previa.Request.FontSizePt);
        Assert.Equal(Vermelho, previa.Request.FillColor);
        Assert.Contains("#FF0000", previa.Description, StringComparison.Ordinal);

        // O prefixo de subset nao pode contar como troca de familia. Sem esta
        // tira, `ABCDEE+ArialMT` != `ArialMT` e o painel acharia que o usuario
        // pediu outra fonte so por abrir o painel.
        Assert.Equal("ABCDEE", alvo.Font!.SubsetPrefix);
        Assert.Equal("ArialMT", TextStylePlanner.EffectiveFamily(alvo));

        // --- Aplicar: o mesmo pedido vai para o comando ----------------------
        var comando = new ChangeTextStyleCommand(alvo, previa.Request, engine, obstacles);
        comando.Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
        Assert.Single(plans);

        var estilo = plans[0].Style;
        Assert.NotNull(estilo);
        Assert.Equal("1 0 0 rg", estilo!.FillColorOperator);
        Assert.Equal("0 g", estilo.RestoreFillColorOperator);
        Assert.Equal(alvo.CurrentText, plans[0].NewText);

        // --- Gravar e conferir o arquivo -------------------------------------
        var original = AnalysisTestSupport.CorpusPath(Arquivo);
        var salvo = Path.Combine(directory, "cor-hard-09.pdf");
        File.Copy(original, salvo, overwrite: true);
        new IncrementalPatchWriter().Apply(salvo, salvo, plans);

        var bytesOriginais = File.ReadAllBytes(original);
        var bytesSalvos = File.ReadAllBytes(salvo);

        Assert.True(
            bytesSalvos.Length > bytesOriginais.Length
            && bytesSalvos.AsSpan(0, bytesOriginais.Length).SequenceEqual(bytesOriginais),
            "o prefixo do salvo nao e byte-identico ao original");

        // --- A tinta: vermelho onde devia, zero nas outras linhas ------------
        using var antes = EditPixelSupport.Render(original);
        using var depois = EditPixelSupport.Render(salvo);

        Assert.Equal(0, EditPixelSupport.RedDominantCount(antes, alvo.BoundingBox));
        var vermelho = EditPixelSupport.RedDominantCount(depois, alvo.BoundingBox);
        Assert.True(vermelho > 20, $"a linha editada nao ficou vermelha ({vermelho} px)");

        var tinta = EditPixelSupport.InkColor(depois, alvo.BoundingBox);
        Assert.True(
            tinta.R > tinta.G + 60 && tinta.R > tinta.B + 60,
            $"a tinta da linha editada nao e vermelha: R={tinta.R:0.#} G={tinta.G:0.#} B={tinta.B:0.#}");

        var vizinhos = page.TextObjects.Where(t => !ReferenceEquals(t, alvo)).ToList();
        Assert.True(vizinhos.Count >= 3, "a pagina precisa de vizinhos para a prova de nao-vazamento");
        foreach (var vizinho in vizinhos)
        {
            Assert.Equal(0, EditPixelSupport.RedDominantCount(depois, vizinho.BoundingBox));
        }

        SavePng(antes, Path.Combine(directory, "cor-antes.png"));
        SavePng(depois, Path.Combine(directory, "cor-depois.png"));

        File.WriteAllText(
            Path.Combine(directory, "cor-levantamento.md"),
            RelatorioCor(alvo, vizinhos, previa, plans[0], bytesOriginais, bytesSalvos, tinta),
            new UTF8Encoding(false));
    }

    // ============================= B. corpo maior: reflow com aviso ----

    [Fact]
    public void Evidencia_Corpo_Maior_Reflui_Com_Aviso()
    {
        var directory = Pasta();
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(Arquivo));
        var page = model.Pages[0];
        var engine = new TextEngine();
        var obstacles = EditPlanBuilder.Obstacles(page);
        var alvo = Bloco(page, AlvoReflow);

        Assert.Equal(16.0, alvo.FontSize, 3);

        // --- Primeiro a medida que contradiz o senso comum -------------------
        //
        // Aumentar o corpo de um texto INTACTO nao reflowa: o motor usa
        // `StyleAvailableWidth = max(avanco do texto original no estilo novo,
        // aresta)`, entao a caixa cresce junto com o texto. Medido aqui, na
        // pagina real, para que a proxima janela nao "conserte" isso.
        var semEdicao = TextStylePlanner.Preview(alvo, null, null, 20.0, null, engine, obstacles);
        Assert.True(semEdicao.CanApply, semEdicao.Message);
        Assert.Equal(TextEditLevel.Native, semEdicao.Level);
        Assert.DoesNotContain("reflow", semEdicao.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // --- Agora o caso real: o texto foi editado e ficou maior que a caixa -
        //
        // E a sequencia "editei o texto inline e depois aumentei a fonte". O
        // motor mede o texto CORRENTE contra a largura disponivel, que continua
        // sendo a do texto ORIGINAL: nao cabe mais, e o reflow entra.
        var original = alvo.CurrentText;
        alvo.CurrentText = alvo.OriginalText + " com um rabo bem comprido acrescentado";

        var previa = TextStylePlanner.Preview(alvo, null, null, 20.0, null, engine, obstacles);

        Assert.True(previa.CanApply, previa.Message);
        Assert.False(previa.IsRefused);
        Assert.Equal(TextEditLevel.Reflow, previa.Level);
        Assert.True(previa.HasWarning, "o reflow tem de vir com aviso, nao em silencio");
        Assert.Equal(previa.Warning, previa.Message);
        Assert.Contains("reflow", previa.Warning!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("corpo 20 pt", previa.Description, StringComparison.Ordinal);

        // --- Aplicar e gravar ------------------------------------------------
        var comando = new ChangeTextStyleCommand(alvo, previa.Request, engine, obstacles);
        comando.Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
        Assert.Single(plans);

        var reflow = plans[0].Reflow;
        Assert.NotNull(reflow);
        Assert.Equal(1.0, reflow!.FontScale, 6);
        Assert.True(reflow.Lines.Count > 1, $"o reflow tinha de quebrar em linhas, veio {reflow.Lines.Count}");

        var caminhoOriginal = AnalysisTestSupport.CorpusPath(Arquivo);
        var salvo = Path.Combine(directory, "reflow-hard-09.pdf");
        File.Copy(caminhoOriginal, salvo, overwrite: true);
        new IncrementalPatchWriter().Apply(salvo, salvo, plans);

        var bytesOriginais = File.ReadAllBytes(caminhoOriginal);
        var bytesSalvos = File.ReadAllBytes(salvo);

        Assert.True(
            bytesSalvos.Length > bytesOriginais.Length
            && bytesSalvos.AsSpan(0, bytesOriginais.Length).SequenceEqual(bytesOriginais),
            "o prefixo do salvo nao e byte-identico ao original");

        // --- O que foi gravado no arquivo ------------------------------------
        //
        // O reflow reescreve o stream existente (nao anexa um novo, como a
        // insercao da S11b faz), entao o stream 0 e o que carrega as linhas — e
        // ele carrega tambem os outros tres blocos da mesma pagina.
        var streamOriginal = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(caminhoOriginal, 0, streamIndex: 0));
        var stream = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(salvo, 0, streamIndex: 0));

        // Um bloco a menos, `Lines.Count` blocos a mais. Contar so o total daria
        // 8 e nao diria nada; a conta relativa e o que prova que o bloco virou
        // linhas e que os vizinhos da mesma stream ficaram intactos.
        Assert.Equal(ContarTj(streamOriginal) - 1 + reflow.Lines.Count, ContarTj(stream));
        Assert.Contains("acrescentado", stream, StringComparison.Ordinal);

        // --- A tinta ---------------------------------------------------------
        using var antes = EditPixelSupport.Render(caminhoOriginal);
        using var depois = EditPixelSupport.Render(salvo);

        var caixa = alvo.BoundingBox;
        var regiao = new ModelBounds(
            caixa.Left - 4,
            caixa.Bottom - reflow.BlockHeightPt - 4,
            caixa.Width + 8,
            caixa.Height + reflow.BlockHeightPt + 8);

        // 1) A promessa central do editor: o resto da pagina nao muda.
        var pixelsRegiao = EditPixelSupport.ToPixels(regiao, antes.Height);
        var fora = EditPixelSupport.DiffRatio(antes, depois, pixelsRegiao);
        Assert.True(fora <= 0.005, $"fora do bloco {fora:P3} dos pixels mudaram");

        // 2) E a regiao do bloco mudou de verdade (sem isto o teste seria vacuo).
        var dentro = EditPixelSupport.DiffRatioInside(antes, depois, pixelsRegiao);
        Assert.True(dentro > 0, "o reflow nao escreveu nada na regiao do bloco");

        // 3) A caixa da diferenca: a medida de que o reflow ESCREVEU.
        //
        // O numero do DEFEITO (as cinco linhas empilhadas em ~20 pt) NAO e
        // assercao aqui. Ele vive em `Defeito_Aberto_ReflowEmpilhaAsLinhas`, um
        // teste cujo nome diz que e o defeito e que existe para ser APAGADO
        // quando o reflow for corrigido — ver o comentario la.
        var (mudados, bbox) = DiffBounds(antes, depois);
        Assert.True(mudados > 0, "nenhum pixel mudou");

        SavePng(antes, Path.Combine(directory, "reflow-antes.png"));
        SavePng(depois, Path.Combine(directory, "reflow-depois.png"));

        alvo.CurrentText = original;

        File.WriteAllText(
            Path.Combine(directory, "reflow-levantamento.md"),
            RelatorioReflow(alvo, semEdicao, previa, reflow, bbox, mudados, fora, bytesOriginais, bytesSalvos),
            new UTF8Encoding(false));
    }

    // ============================= B2. o defeito aberto, nomeado ---------

    [Fact]
    public void Defeito_Aberto_ReflowEmpilhaAsLinhas()
    {
        // ESTE TESTE EXISTE PARA SER APAGADO.
        //
        // R2 da revisao da S11c: a assercao do defeito vivia DENTRO de
        // `Evidencia_Corpo_Maior_Reflui_Com_Aviso` — um teste cujo nome promete
        // que o reflow funciona. Ia ficar vermelho quando o reflow fosse
        // corrigido, de proposito, para forcar a atualizacao do `BLOQUEIOS.md`.
        // A intencao era boa e o efeito era uma MINA: a janela seguinte ve um
        // teste "de evidencia" vermelho e o CONSERTA — apagando a prova em vez
        // de atualizar o registro. Aqui o nome diz o que ele e: quem corrigir o
        // reflow APAGA ESTE TESTE e atualiza o `BLOQUEIOS.md`.
        //
        // A preparacao e copiada (e nao extraida para um helper) de proposito:
        // este teste tem de poder desaparecer sem deixar codigo morto nem
        // obrigar a reeditar a evidencia.
        var directory = Pasta();
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(Arquivo));
        var page = model.Pages[0];
        var engine = new TextEngine();
        var obstacles = EditPlanBuilder.Obstacles(page);
        var alvo = Bloco(page, AlvoReflow);

        alvo.CurrentText = alvo.OriginalText + " com um rabo bem comprido acrescentado";

        var previa = TextStylePlanner.Preview(alvo, null, null, 20.0, null, engine, obstacles);
        Assert.True(previa.CanApply, previa.Message);
        new ChangeTextStyleCommand(alvo, previa.Request, engine, obstacles).Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
        Assert.Single(plans);

        var reflow = plans[0].Reflow;
        Assert.NotNull(reflow);

        // Guarda de vacuidade: uma linha so nao empilha, e o teste passaria
        // medindo um caso que nao exercita o defeito.
        Assert.True(
            reflow!.Lines.Count > 1,
            $"o reflow nao quebrou em linhas (veio {reflow!.Lines.Count}) — a prova do defeito nao existe");

        var salvo = Path.Combine(directory, "reflow-defeito.pdf");
        File.Copy(AnalysisTestSupport.CorpusPath(Arquivo), salvo, overwrite: true);
        new IncrementalPatchWriter().Apply(salvo, salvo, plans);

        using var antes = EditPixelSupport.Render(AnalysisTestSupport.CorpusPath(Arquivo));
        using var depois = EditPixelSupport.Render(salvo);

        var (mudados, bbox) = DiffBounds(antes, depois);
        Assert.True(mudados > 0, "nenhum pixel mudou");

        // O defeito: as linhas descem com `0 -1.2 Td`, e o `Td` traduz em
        // UNIDADES DE TEXTO nao escaladas. Quando a escala do texto vem do `Tf`
        // (sem `cm`, que e o caso do `hard-09` e do PDF comum), cinco linhas de
        // 20 pt caem a 1,2 pt uma da outra e se empilham: a caixa da diferenca
        // fica com ~20 pt de altura em vez de ~124 pt.
        //
        // O dono do conserto e o writer (`IncrementalPatchWriter`), nomeado no
        // `BLOQUEIOS.md`. NAO trocar `LineStepTextUnits` por `LineStepPt`:
        // conserta o `hard-09` e quebra todo arquivo que escala por `cm`.
        Assert.True(
            bbox.Height < reflow.BlockHeightPt / 2,
            $"o reflow passou a desenhar as linhas separadas ({bbox.Height:0.#} pt contra " +
            $"{reflow.BlockHeightPt:0.#} pt de bloco): o defeito registrado em BLOQUEIOS.md foi " +
            "corrigido — apague este teste e atualize o registro");
    }

    // ============================= C. recusa e nada-a-mudar: nada e escrito ----

    [Fact]
    public void Evidencia_Da_Recusa_E_Do_Nada_A_Mudar()
    {
        var directory = Pasta();
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(Arquivo));
        var page = model.Pages[0];
        var engine = new TextEngine();
        var obstacles = EditPlanBuilder.Obstacles(page);
        var alvo = Bloco(page, AlvoSubset);

        // --- 1. Recusa por invadir o vizinho ---------------------------------
        //
        // 60 pt nesta pagina empurra a caixa em cima da linha de baixo. O motor
        // calcula, ve que nem reduzindo a 80% cabe, e RECUSA com o motivo.
        var recusa = TextStylePlanner.Preview(alvo, null, null, 60.0, null, engine, obstacles);

        Assert.True(recusa.IsRefused);
        Assert.False(recusa.CanApply);
        Assert.False(recusa.IsNoOp);
        Assert.NotNull(recusa.Reason);
        Assert.Contains("vizinho", recusa.Reason!, StringComparison.OrdinalIgnoreCase);

        // O comando recusa NO CONSTRUTOR — e a UI captura isso.
        var erro = Assert.Throws<InvalidOperationException>(
            () => new ChangeTextStyleCommand(alvo, recusa.Request, engine, obstacles));
        Assert.Equal(recusa.Reason, erro.Message);

        // A ARMADILHA: a recusa nao pode ter sujado o modelo. Se tivesse, o
        // painel mostraria a fonte nova e o Salvar gravaria uma coisa que o
        // usuario nunca conseguiu aplicar.
        Assert.Null(alvo.CurrentFontSize);
        Assert.Null(alvo.CurrentFontFamily);
        Assert.Null(alvo.CurrentFillColor);
        Assert.Equal(20.0, alvo.FontSize, 3);
        Assert.Equal(20.0, TextStylePlanner.EffectiveFontSize(alvo), 3);

        // E nao ha plano nenhum para gravar: o arquivo nao muda um byte.
        Assert.Empty(EditPlanBuilder.CollectDirtyPlans(model.Pages, engine));

        // --- 2. Nada a mudar: o botao Aplicar fica desabilitado ---------------
        //
        // O painel abre com o estilo EFETIVO do bloco. Se a comparacao fosse
        // contra o campo cru (`CurrentFontSize`, que e null), o painel acharia
        // que o usuario pediu "0 pt" e ofereceria aplicar para nao mudar nada.
        var igual = TextStylePlanner.Preview(
            alvo,
            TextStylePlanner.EffectiveFamily(alvo),
            null,
            TextStylePlanner.EffectiveFontSize(alvo),
            TextStylePlanner.EffectiveFillColor(alvo),
            engine,
            obstacles);

        Assert.True(igual.IsNoOp);
        Assert.False(igual.CanApply);
        Assert.False(igual.IsRefused);
        Assert.True(igual.Request.IsEmpty);
        Assert.Equal("Estilo (sem alteracao)", igual.Description);

        var erroVazio = Assert.Throws<InvalidOperationException>(
            () => new ChangeTextStyleCommand(alvo, igual.Request, engine, obstacles));
        Assert.Contains("Nada a mudar", erroVazio.Message, StringComparison.Ordinal);

        // A tolerancia: 0,005 pt de diferenca nao e troca de corpo. O campo da
        // UI carrega um double e o modelo guarda o valor da matriz do PDF
        // (19,994999...); sem tolerancia, abrir o painel ja marcaria "mudou".
        var tolerancia = TextStylePlanner.Preview(
            alvo, null, null, TextStylePlanner.EffectiveFontSize(alvo) + 0.005, null, engine, obstacles);
        Assert.True(tolerancia.IsNoOp, "meio centesimo de ponto nao pode contar como troca de corpo");

        // --- 3. Familia sem arquivo: oferecida na lista, recusada pelo motor --
        //
        // Armadilha nº 7: `FontChoice.CanEmbed == false` aparece na lista e a
        // troca e recusada pelo MOTOR. A UI nao pode decidir isso sozinha.
        //
        // A familia pedida tem de ser OUTRA. Pedir `ArialMT` aqui nao serve: e a
        // familia do proprio bloco, entao a resposta correta e "nada a mudar" —
        // ver a assercao seguinte, que e o defeito que esta sessao achou.
        var semArquivo = TextStylePlanner.Preview(
            alvo, "Times New Roman", null, null, null, engine, obstacles);

        Assert.True(semArquivo.IsRefused);
        Assert.NotNull(semArquivo.Reason);
        Assert.Contains("/FontFile2", semArquivo.Reason!, StringComparison.Ordinal);

        // O contrapositivo, e a prova do defeito corrigido nesta sessao: a familia
        // do PROPRIO documento nao e uma troca de fonte. Antes da correcao o
        // efetivo vinha `+ArialMT` (o `+` do subset sobrava), a comparacao dava
        // "diferente", o pedido saia com familia e sem arquivo — e o motor
        // recusava. Ou seja: **nao dava para trocar a cor de nenhum texto com
        // fonte de subset**, que e a maioria dos PDFs.
        var mesmaFamilia = TextStylePlanner.Preview(alvo, "ArialMT", null, null, null, engine, obstacles);

        Assert.True(mesmaFamilia.IsNoOp, "a familia do proprio documento nao pode contar como troca");
        Assert.Null(mesmaFamilia.Request.FontFamily);

        Assert.Null(alvo.CurrentFontFamily);
        Assert.Empty(EditPlanBuilder.CollectDirtyPlans(model.Pages, engine));

        File.WriteAllText(
            Path.Combine(directory, "recusa-levantamento.md"),
            RelatorioRecusa(alvo, recusa, igual, tolerancia, semArquivo),
            new UTF8Encoding(false));
    }

    // ======================================================== apoio ----

    private static string Pasta()
    {
        var directory = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s11c");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static TextObject Bloco(PageModel page, string id)
    {
        var alvo = page.TextObjects.FirstOrDefault(t => t.Id == id);

        // Guarda de vacuidade: sem o bloco, o teste tem de falhar aqui e nao
        // passar medindo o vazio.
        return alvo ?? throw new InvalidOperationException(
            $"guarda de vacuidade: '{Arquivo}' sem o bloco '{id}'");
    }

    private static void SavePng(SKBitmap bitmap, string path)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.OpenWrite(path);
        data.SaveTo(file);
    }

    /// <summary>Quantos <c>Tj</c> o stream mostra — um por linha de texto desenhada.</summary>
    private static int ContarTj(string stream) =>
        System.Text.RegularExpressions.Regex.Matches(stream, @"\)\s*Tj").Count;

    /// <summary>
    /// Caixa, em pontos da pagina, dos pixels que mudaram entre dois renders.
    /// </summary>
    /// <remarks>
    /// <b>Existe para medir onde a tinta foi parar</b>, e nao para julgar: o
    /// defeito do reflow registrado em <c>BLOQUEIOS.md</c> se prova por esta
    /// caixa, e nenhuma assercao de "algo mudou dentro da regiao" consegue ve-la —
    /// a regiao e grande de proposito e engole as linhas empilhadas.
    /// </remarks>
    private static (int Count, ModelBounds Box) DiffBounds(SKBitmap antes, SKBitmap depois)
    {
        var a = new byte[antes.RowBytes * antes.Height];
        System.Runtime.InteropServices.Marshal.Copy(antes.GetPixels(), a, 0, a.Length);
        var b = new byte[depois.RowBytes * depois.Height];
        System.Runtime.InteropServices.Marshal.Copy(depois.GetPixels(), b, 0, b.Length);

        var largura = Math.Min(antes.Width, depois.Width);
        var altura = Math.Min(antes.Height, depois.Height);

        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, n = 0;

        for (var y = 0; y < altura; y++)
        {
            for (var x = 0; x < largura; x++)
            {
                var ia = (y * antes.RowBytes) + (x * 4);
                var ib = (y * depois.RowBytes) + (x * 4);

                if (Math.Abs(a[ia] - b[ib]) <= EditPixelSupport.ChannelThreshold
                    && Math.Abs(a[ia + 1] - b[ib + 1]) <= EditPixelSupport.ChannelThreshold
                    && Math.Abs(a[ia + 2] - b[ib + 2]) <= EditPixelSupport.ChannelThreshold)
                {
                    continue;
                }

                n++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (n == 0)
        {
            return (0, ModelBounds.Empty);
        }

        // Pixel tem Y para baixo; a pagina tem Y para cima.
        const double escala = EditPixelSupport.Scale;
        var esquerda = minX / escala;
        var direita = (maxX + 1) / escala;
        var inferior = (altura - (maxY + 1)) / escala;
        var topo = (altura - minY) / escala;

        return (n, new ModelBounds(esquerda, inferior, direita - esquerda, topo - inferior));
    }

    private static string RelatorioCor(
        TextObject alvo,
        IReadOnlyList<TextObject> vizinhos,
        TextStylePreview previa,
        TextEditPlan plan,
        byte[] originalBytes,
        byte[] savedBytes,
        (double R, double G, double B, int Count) tinta)
    {
        var r = new StringBuilder();
        r.AppendLine("# S11c — cor trocada pelo caminho do painel (documento real)");
        r.AppendLine();
        r.AppendLine("Gerado por `S11cEvidenceTests`. Nao versionado.");
        r.AppendLine();
        r.AppendLine("| Medida | Valor |");
        r.AppendLine("| --- | --- |");
        r.AppendLine($"| Arquivo de origem | `{Arquivo}` |");
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Bloco editado | `{alvo.Id}` \"{alvo.OriginalText}\" |"));
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Fonte do bloco | `/BaseFont` = `{alvo.Font!.BaseFont}`, prefixo = `{alvo.Font.SubsetPrefix}` |"));
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Familia efetiva (painel) | `{TextStylePlanner.EffectiveFamily(alvo)}` — prefixo retirado |"));
        r.AppendLine("| Controles do painel | familia = efetiva, corpo = efetivo, **cor = #FF0000** |");
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Pedido que saiu | fonte `{previa.Request.FontFamily ?? "null"}` · " +
            $"corpo `{previa.Request.FontSizePt?.ToString("0.##", CultureInfo.InvariantCulture) ?? "null"}` · " +
            $"cor `{previa.Request.FillColor}` |"));
        r.AppendLine($"| Nivel | `{previa.Level}` |");
        r.AppendLine($"| Descricao | `{previa.Description}` |");
        r.AppendLine($"| Aviso do motor | `{previa.Warning}` |");
        r.AppendLine($"| Operador novo | `{plan.Style!.FillColorOperator}` |");
        r.AppendLine($"| Operador de volta | `{plan.Style.RestoreFillColorOperator}` |");
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Tinta da linha depois | R={tinta.R:0.#} G={tinta.G:0.#} B={tinta.B:0.#} ({tinta.Count} px) |"));
        r.AppendLine($"| Original | {originalBytes.Length} bytes |");
        r.AppendLine($"| Salvo | {savedBytes.Length} bytes |");
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Acrescimo | {savedBytes.Length - originalBytes.Length} bytes |"));
        r.AppendLine("| Prefixo byte-identico | sim |");
        r.AppendLine();
        r.AppendLine("## O que este caso prova");
        r.AppendLine();
        r.AppendLine("O painel tinha os **tres** controles preenchidos e o pedido saiu com **um**");
        r.AppendLine("campo. Sem esse corte, a troca de cor viraria troca de fonte: o motor");
        r.AppendLine("recusaria por falta de arquivo, ou embutiria a fonte inteira (a S14 mediu");
        r.AppendLine("570.448 bytes) para pintar um texto de vermelho.");
        r.AppendLine();
        r.AppendLine("Vizinhos conferidos por pixel (nenhum pixel vermelho depois):");
        r.AppendLine();
        foreach (var vizinho in vizinhos)
        {
            r.AppendLine($"- `{vizinho.Id}` \"{vizinho.OriginalText}\"");
        }

        r.AppendLine();
        r.AppendLine("## Conferencia estrutural");
        r.AppendLine();
        r.AppendLine("```bash");
        r.AppendLine("tools/check-pdf-invariants.py artifacts/analysis/s11c/cor-hard-09.pdf");
        r.AppendLine("native/qpdf/qpdf.exe --check artifacts/analysis/s11c/cor-hard-09.pdf");
        r.AppendLine("```");

        return r.ToString();
    }

    private static string RelatorioReflow(
        TextObject alvo,
        TextStylePreview semEdicao,
        TextStylePreview comEdicao,
        ReflowPlan reflow,
        ModelBounds bbox,
        int mudados,
        double fora,
        byte[] originalBytes,
        byte[] savedBytes)
    {
        var r = new StringBuilder();
        r.AppendLine("# S11c — corpo maior com reflow e aviso (documento real)");
        r.AppendLine();
        r.AppendLine("Gerado por `S11cEvidenceTests`. Nao versionado.");
        r.AppendLine();
        r.AppendLine("| Medida | Valor |");
        r.AppendLine("| --- | --- |");
        r.AppendLine($"| Arquivo de origem | `{Arquivo}` |");
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Bloco | `{alvo.Id}` \"{alvo.OriginalText}\" (Courier {alvo.FontSize:0.#} pt) |"));
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Caixa original | L={alvo.BoundingBox.Left:0.##} B={alvo.BoundingBox.Bottom:0.##} " +
            $"W={alvo.BoundingBox.Width:0.##} H={alvo.BoundingBox.Height:0.##} |"));
        r.AppendLine("| Pedido | corpo 20 pt (de 16 pt) |");
        r.AppendLine();
        r.AppendLine("## Duas medidas, e a primeira e a que surpreende");
        r.AppendLine();
        r.AppendLine("| Texto | Nivel | Reflow | Aviso |");
        r.AppendLine("| --- | --- | --- | --- |");
        r.AppendLine($"| **Intacto** | `{semEdicao.Level}` | nao | `{semEdicao.Warning}` |");
        r.AppendLine($"| **Editado (maior que a caixa)** | `{comEdicao.Level}` | sim | `{comEdicao.Warning}` |");
        r.AppendLine();
        r.AppendLine("Aumentar o corpo de um texto **intacto nao reflowa**. O motor usa");
        r.AppendLine("`StyleAvailableWidth = max(avanco do texto original no estilo novo, aresta)`:");
        r.AppendLine("a caixa cresce junto com o texto, que e o que reestilizar significa. Quem");
        r.AppendLine("dispara o reflow e o texto corrente ser **maior que a caixa** — a sequencia");
        r.AppendLine("real \"editei o texto e depois aumentei a fonte\". Esta tabela existe para");
        r.AppendLine("que a proxima janela nao trate a ausencia de reflow como defeito.");
        r.AppendLine();
        r.AppendLine("| Medida do reflow | Valor |");
        r.AppendLine("| --- | --- |");
        r.AppendLine($"| Linhas | {reflow.Lines.Count} |");
        r.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| Escala de fonte | {reflow.FontScale:0.###} |"));
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Passo de linha | {reflow.LineStepTextUnits:0.####} unidades de texto |"));
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Altura do bloco | {reflow.BlockHeightPt:0.##} pt |"));
        r.AppendLine($"| Pixels diferentes | {mudados} |");
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Caixa da diferenca | L={bbox.Left:0.##} B={bbox.Bottom:0.##} " +
            $"W={bbox.Width:0.##} **H={bbox.Height:0.##}** pt |"));
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Fora da regiao do bloco | {fora:P3} dos pixels |"));
        r.AppendLine($"| Original | {originalBytes.Length} bytes |");
        r.AppendLine($"| Salvo | {savedBytes.Length} bytes |");
        r.AppendLine("| Prefixo byte-identico | sim |");
        r.AppendLine();
        r.AppendLine("## DEFEITO ABERTO — o reflow empilha as linhas");
        r.AppendLine();
        r.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"A caixa da diferenca tem **{bbox.Height:0.#} pt de altura** para " +
            $"**{reflow.Lines.Count} linhas de 20 pt**. As linhas foram escritas uma em"));
        r.AppendLine("cima da outra. O trecho gravado explica:");
        r.AppendLine();
        r.AppendLine("```");
        r.AppendLine("BT /F4 16 Tf 60 660 Td /F4 20 Tf");
        r.AppendLine("(Courier) Tj");
        r.AppendLine("0 -1.2 Td");
        r.AppendLine("(monoespacada) Tj");
        r.AppendLine("...");
        r.AppendLine("```");
        r.AppendLine();
        r.AppendLine("O `Td` trabalha em unidades de texto **nao escaladas**: 1 unidade so vale");
        r.AppendLine("`vScale` pontos quando existe um `cm` escalando antes do `BT`. Neste arquivo");
        r.AppendLine("— e no PDF comum — a escala vem do `Tf`, entao `0 -1.2 Td` desce 1,2 pt em");
        r.AppendLine("vez de 24 pt.");
        r.AppendLine();
        r.AppendLine("**Nao foi corrigido nesta sessao de proposito.** O conserto e no writer, e o");
        r.AppendLine("escopo da S11c proibe mexer nele. Registro completo em `BLOQUEIOS.md`.");
        r.AppendLine();
        r.AppendLine("### Por que a S13 nao pegou");
        r.AppendLine();
        r.AppendLine("O teste de pixel da S13 (`ReflowPixelDiffTests`) assere duas coisas: o resto da");
        r.AppendLine("pagina mudou pouco e a **regiao do bloco** mudou **algo**. A regiao e a caixa");
        r.AppendLine("do bloco mais a altura recomposta — grande o bastante para engolir as linhas");
        r.AppendLine("empilhadas. \"Mudou algo dentro da regiao\" passa com as cinco linhas");
        r.AppendLine("sobrepostas. Falta a assercao de **separacao**, que e a que este levantamento");
        r.AppendLine("faz com a caixa da diferenca.");
        r.AppendLine();
        r.AppendLine("## O que conferir nos PNGs");
        r.AppendLine();
        r.AppendLine("`reflow-antes.png` / `reflow-depois.png`: a linha do rodape fica **borrada**");
        r.AppendLine("(cinco linhas no mesmo lugar), e nao cinco linhas legiveis. A imagem mostra o");
        r.AppendLine("defeito; ela nao e a prova dele — a prova e a altura da caixa acima.");
        r.AppendLine();
        r.AppendLine("## Conferencia estrutural");
        r.AppendLine();
        r.AppendLine("```bash");
        r.AppendLine("tools/check-pdf-invariants.py artifacts/analysis/s11c/reflow-hard-09.pdf");
        r.AppendLine("native/qpdf/qpdf.exe --check artifacts/analysis/s11c/reflow-hard-09.pdf");
        r.AppendLine("```");

        return r.ToString();
    }

    private static string RelatorioRecusa(
        TextObject alvo,
        TextStylePreview recusa,
        TextStylePreview igual,
        TextStylePreview tolerancia,
        TextStylePreview semArquivo)
    {
        var r = new StringBuilder();
        r.AppendLine("# S11c — recusa, nada-a-mudar e familia sem arquivo");
        r.AppendLine();
        r.AppendLine("Gerado por `S11cEvidenceTests`. Nao versionado. Nenhum PDF e salvo:");
        r.AppendLine("**a promessa aqui e que nada muda**, e ela se prova nao escrevendo.");
        r.AppendLine();
        r.AppendLine($"Bloco: `{alvo.Id}` \"{alvo.OriginalText}\", {alvo.FontSize:0.#} pt.");
        r.AppendLine();
        r.AppendLine("| Caso | Pedido | `CanApply` | `IsNoOp` | Mensagem |");
        r.AppendLine("| --- | --- | --- | --- | --- |");
        r.AppendLine($"| Invade o vizinho | corpo 60 pt | {recusa.CanApply} | {recusa.IsNoOp} | `{recusa.Reason}` |");
        r.AppendLine($"| Estilo atual | os tres efetivos | {igual.CanApply} | {igual.IsNoOp} | `{igual.Description}` |");
        r.AppendLine($"| Meio centesimo | corpo efetivo + 0,005 | {tolerancia.CanApply} | {tolerancia.IsNoOp} | `{tolerancia.Message}` |");
        r.AppendLine($"| Familia sem arquivo | `ArialMT` sem `FilePath` | {semArquivo.CanApply} | {semArquivo.IsNoOp} | `{semArquivo.Reason}` |");
        r.AppendLine();
        r.AppendLine("## O que este caso prova");
        r.AppendLine();
        r.AppendLine("1. **A recusa nao suja o modelo.** Depois de o construtor lancar");
        r.AppendLine("   `InvalidOperationException`, `CurrentFontSize`, `CurrentFontFamily` e");
        r.AppendLine("   `CurrentFillColor` continuam **nulos** — o painel segue mostrando o estilo");
        r.AppendLine("   antigo e o Salvar nao grava nada.");
        r.AppendLine("2. **Nada-a-mudar nao e recusa.** Sao dois estados: a recusa tem motivo e");
        r.AppendLine("   pinta o painel de vermelho; o nada-a-mudar so desabilita o botao.");
        r.AppendLine("3. **O prefixo de subset nao conta como troca de familia.** `ABCDEE+ArialMT`");
        r.AppendLine("   comparado cru com `ArialMT` daria \"mudou a fonte\" so por abrir o painel.");
        r.AppendLine("4. **Familia sem arquivo e recusada pelo motor**, nao pela UI: a lista pode");
        r.AppendLine("   oferecer, quem decide e `EditWithStyle`, e o motivo fala de `/FontFile2`.");
        r.AppendLine();
        r.AppendLine("`EditPlanBuilder.CollectDirtyPlans` devolveu **vazio** nos tres casos —");
        r.AppendLine("nenhum byte de nenhum arquivo muda.");

        return r.ToString();
    }
}
