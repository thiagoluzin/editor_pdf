using PDFStudio.DocumentModel;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// O que o painel de propriedades mostra (S09, tarefa 3).
/// </summary>
/// <remarks>
/// <para>
/// A projecao vive em <see cref="TextObjectDescription"/>, no modelo, e nao no
/// XAML do painel — justamente para poder ser testada aqui. O projeto de teste de
/// unidade nao referencia <c>PDFStudio.UI</c> (que e <c>net10.0-windows</c>), e
/// sem isso as duas armadilhas que mais enganam — nº 10 (cor sem RGB) e nº 11
/// (estado de fonte) — ficariam sem nenhuma verificacao automatica.
/// </para>
/// <para>
/// Cobre tambem o item do DoD "hard-03 (Type3) e hard-04 (CID sem /ToUnicode)
/// aparecem como nao-editaveis <b>com motivo legivel</b>".
/// </para>
/// </remarks>
public sealed class TextObjectDescriptionTests
{
    // -------------------------------------------------- nao editavel (nº 13) --

    /// <summary>Type3: os glifos sao desenho. O painel diz isso, com o motivo.</summary>
    [Fact]
    public void Hard03_Type3_NaoEditavelComMotivoLegivel()
    {
        var text = AnalysisTestSupport.TextContaining("hard-03-type3.pdf", "AB");
        var description = TextObjectDescription.From(text);

        Assert.True(description.IsNonEditable);
        Assert.False(text.IsNativelyEditable);
        Assert.Contains("Vetorial", description.Capability, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(description.Reason));
        Assert.Contains("desenho", description.Reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// CID sem <c>/ToUnicode</c>: o texto <b>nao pode ser lido</b>. O painel tem
    /// que dizer isso em vez de mostrar os bytes CID como se fossem conteudo.
    /// </summary>
    [Fact]
    public void Hard04_CidSemToUnicode_NaoEditavelComMotivoLegivel()
    {
        var page = AnalysisTestSupport.Analyze("hard-04-identity-h-sem-tounicode.pdf").Pages[0];
        var cid = Assert.Single(page.TextObjects, t => t.Font?.IsCid == true);

        var description = TextObjectDescription.From(cid);

        Assert.True(description.IsNonEditable);
        Assert.Contains("Desconhecido", description.Capability, StringComparison.Ordinal);
        Assert.Contains("ToUnicode", description.Reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Controle: texto comum do corpus <b>nao</b> pode aparecer como nao
    /// editavel. Marcar demais destruiria a confianca na UI.
    /// </summary>
    /// <remarks>
    /// <see cref="TextObjectDescription.Reason"/> <b>nao</b> fica vazio aqui: o
    /// avaliador sempre explica o veredito, inclusive o positivo. O painel so
    /// desenha o motivo dentro do selo, cuja visibilidade e
    /// <c>IsNonEditable</c> — entao o motivo positivo nunca chega a tela. Zerar
    /// o campo aqui apagaria informacao do modelo para agradar o teste.
    /// </remarks>
    [Fact]
    public void TextoComum_NaoEhMarcadoComoNaoEditavel()
    {
        var text = AnalysisTestSupport.TextContaining("sample-01-texto-1pagina.pdf", "Amostra 01");
        var description = TextObjectDescription.From(text);

        Assert.False(description.IsNonEditable);
        Assert.True(text.IsNativelyEditable);
        Assert.Contains("Nativo", description.Capability, StringComparison.Ordinal);
        Assert.Contains("edicao nativa", description.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// Texto invisivel (<c>Tr 3</c> e <c>Tr 7</c>) continua sendo texto editavel —
    /// o que muda e que ele nao aparece na pagina. O painel avisa sem mentir
    /// sobre a editabilidade.
    /// </summary>
    /// <remarks>
    /// <b>Os dois modos contam.</b> <c>Tr 7</c> (<i>InvisibleAndClip</i>) tambem
    /// nao pinta: o texto entra no caminho de recorte e nao e preenchido. Marcar
    /// so o <c>Tr 3</c> deixaria a amostra <c>hard-05</c> passar com metade do
    /// comportamento por testar — foi o que a primeira execucao deste teste
    /// mostrou (<c>Assert.Single</c> sobre 2 objetos).
    /// </remarks>
    [Fact]
    public void Hard05_TextoInvisivel_AvisaSemMarcarComoNaoEditavel()
    {
        var page = AnalysisTestSupport.Analyze("hard-05-tr3-tr7.pdf").Pages[0];

        var invisible = page.TextObjects.Where(t => t.IsInvisible).ToList();
        Assert.Equal(2, invisible.Count);
        Assert.Contains(invisible, t => t.OriginalText.Contains("Tr3", StringComparison.Ordinal));
        Assert.Contains(invisible, t => t.OriginalText.Contains("CLIP", StringComparison.Ordinal));

        foreach (var text in invisible)
        {
            var description = TextObjectDescription.From(text);

            Assert.Contains("invisivel", description.Notes, StringComparison.OrdinalIgnoreCase);

            // Invisivel nao e o mesmo que nao-editavel: o texto existe e pode ser
            // reescrito. Confundir os dois faria a S11 recusar trabalho possivel.
            Assert.True(text.IsNativelyEditable);
            Assert.False(description.IsNonEditable);
            Assert.Contains("Nativo", description.Capability, StringComparison.Ordinal);
        }
    }

    // -------------------------------------------- cor nao resolvida (nº 10) --

    /// <summary>
    /// O padrao nao tem RGB: o painel mostra <b>cor nao resolvida</b> e o
    /// operador original, em vez de um hexadecimal inventado.
    /// </summary>
    [Fact]
    public void Hard17_PadraoDeTiling_MostraCorNaoResolvidaEOperador()
    {
        var text = AnalysisTestSupport.TextContaining("hard-17-cor-nao-resolvida.pdf", "Padrao de tiling");
        var description = TextObjectDescription.From(text);

        Assert.True(description.IsColorUnresolved);
        Assert.Equal(TextObjectDescription.UnresolvedColorText, description.Color);
        Assert.Equal("/Pattern cs /P1 scn", description.ColorOperator);
        Assert.Contains("cor nao resolvida", description.Notes, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Controle: cor DeviceRGB comum aparece em hexadecimal.</summary>
    [Fact]
    public void Hard17_Rgb_MostraHexadecimal()
    {
        var text = AnalysisTestSupport.TextContaining("hard-17-cor-nao-resolvida.pdf", "Depois do Q volta ao RGB");
        var description = TextObjectDescription.From(text);

        Assert.False(description.IsColorUnresolved);
        Assert.StartsWith("#", description.Color, StringComparison.Ordinal);
        Assert.Equal("#3359E6", description.Color);
    }

    /// <summary>
    /// Controle: <c>/Separation</c> <b>e</b> resolvido pelo PdfPig (tint
    /// transform), entao aparece em hexadecimal e nao como "nao resolvida".
    /// </summary>
    [Fact]
    public void Hard17_Separacao_MostraHexadecimal()
    {
        var text = AnalysisTestSupport.TextContaining("hard-17-cor-nao-resolvida.pdf", "Separacao resolvida");
        var description = TextObjectDescription.From(text);

        Assert.False(description.IsColorUnresolved);
        Assert.Equal(ModelColor.FromGray(0.35).ToString(), description.Color);
    }

    // -------------------------------------------- estado de fonte (nº 11) ----

    /// <summary>
    /// O caso que engana: nome com prefixo de subset e <b>sem</b> arquivo de
    /// fonte. O painel tem que dizer "ausente", nao "embutida".
    /// </summary>
    [Fact]
    public void Hard09_SubsetSemArquivo_PainelDizAusente()
    {
        var text = AnalysisTestSupport.TextContaining("hard-09-fontes-std14-subset.pdf", "ArialMT com prefixo");
        var description = TextObjectDescription.From(text);

        Assert.Contains("Ausente", description.FontEmbedding, StringComparison.Ordinal);
        Assert.Contains("ABCDEE+ArialMT", description.FontName, StringComparison.Ordinal);
    }

    /// <summary>Standard-14 sem arquivo e o caso normal — o painel diz o que e.</summary>
    [Fact]
    public void Hard09_Standard14_PainelDizStandard14()
    {
        var text = AnalysisTestSupport.TextContaining("hard-09-fontes-std14-subset.pdf", "Helvetica Standard-14");
        var description = TextObjectDescription.From(text);

        Assert.Contains("Standard 14", description.FontEmbedding, StringComparison.Ordinal);
    }

    /// <summary><c>Type3</c> nao tem arquivo de fonte: a pergunta nao se aplica.</summary>
    [Fact]
    public void Hard03_Type3_PainelDizNaoSeAplica()
    {
        var text = AnalysisTestSupport.TextContaining("hard-03-type3.pdf", "AB");
        var description = TextObjectDescription.From(text);

        Assert.Contains("Nao se aplica", description.FontEmbedding, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ sem selecao --

    /// <summary>Sem selecao o painel nao mostra campo nenhum com valor falso.</summary>
    [Fact]
    public void SemSelecao_PainelVazio()
    {
        var none = TextObjectDescription.None;

        Assert.Equal(TextObjectDescription.NoSelectionText, none.Text);
        Assert.False(none.IsNonEditable);
        Assert.False(none.IsColorUnresolved);
        Assert.Empty(none.FontName);
        Assert.Empty(none.Capability);
    }

    // ------------------------------------------------- invariantes do corpus --

    /// <summary>
    /// <b>Armadilha nº 13, no corpus inteiro:</b> todo objeto marcado como nao
    /// editavel tem que trazer um motivo legivel. "Nao da" sem "porque" e o que
    /// faz o usuario perder a confianca na UI.
    /// </summary>
    [Fact]
    public void Corpus_Inteiro_NaoEditavelSempreTemMotivoLegivel()
    {
        var problems = new List<string>();
        var nonEditable = 0;

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var model = AnalysisTestSupport.Analyze(Path.GetFileName(path));
            if (model.IsEncrypted)
            {
                continue;
            }

            foreach (var text in model.Pages.SelectMany(p => p.TextObjects))
            {
                if (text.IsNativelyEditable)
                {
                    continue;
                }

                nonEditable++;
                var description = TextObjectDescription.From(text);

                if (!description.IsNonEditable || string.IsNullOrWhiteSpace(description.Reason))
                {
                    problems.Add($"{text.Id} \"{text.OriginalText}\" cap={text.EditCapability} motivo=\"{text.EditCapabilityReason}\"");
                }
            }
        }

        Assert.Empty(problems);

        // Se isto zerar, o invariante passou por vacuidade: o corpus deixaria de
        // exercitar a armadilha sem ninguem perceber.
        Assert.True(nonEditable > 0, "nenhum objeto nao-editavel no corpus");
    }

    /// <summary>
    /// O painel nao pode contradizer o modelo: <c>IsNonEditable</c> tem que ser
    /// exatamente a negacao de <c>TextObject.IsNativelyEditable</c>.
    /// </summary>
    [Fact]
    public void Corpus_Inteiro_PainelConcordaComOModelo()
    {
        var problems = new List<string>();

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var model = AnalysisTestSupport.Analyze(Path.GetFileName(path));
            if (model.IsEncrypted)
            {
                continue;
            }

            foreach (var text in model.Pages.SelectMany(p => p.TextObjects))
            {
                var description = TextObjectDescription.From(text);
                if (description.IsNonEditable == text.IsNativelyEditable)
                {
                    problems.Add($"{text.Id} cap={text.EditCapability} painel={description.IsNonEditable}");
                }

                // A confianca mostrada tem que ser a do objeto, sem espaco.
                if (!description.Confidence.EndsWith('%') || description.Confidence.Contains(' '))
                {
                    problems.Add($"{text.Id} confianca=\"{description.Confidence}\"");
                }
            }
        }

        Assert.Empty(problems);
    }
}
