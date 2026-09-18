using PDFStudio.Core.Split;
using Xunit;

namespace PDFStudio.Tests.Unit.Split;

/// <summary>
/// S17 — o plano antes da gravação (armadilhas 3, 4, 7, 10, 11).
/// </summary>
public class S17PlannerTests : IDisposable
{
    private readonly string _dir;

    public S17PlannerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"s17-planner-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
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

    private SplitOptions Options(
        SplitMode mode,
        string pattern = "documento_parte_{n}.pdf",
        string? range = null,
        int pagesPerFile = 1,
        int bookmarkLevel = 1) =>
        new(mode, _dir, pattern, range, pagesPerFile, bookmarkLevel);

    // ===================== Range =====================

    [Fact]
    public void Range_gera_um_arquivo_por_faixa()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.Range, range: "1-10, 15, 32-74"), 100);

        Assert.False(plan.HasErrors);
        Assert.Equal(3, plan.PartCount);
        Assert.Equal(10, plan.Parts[0].PageCount);
        Assert.Equal(1, plan.Parts[1].PageCount);
        Assert.Equal(43, plan.Parts[2].PageCount);
        Assert.Equal("documento_parte_01.pdf", plan.Parts[0].FileName);
    }

    [Fact]
    public void Range_invalido_nao_gera_plano_nenhum()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.Range, range: "74-32"), 100);

        Assert.True(plan.HasErrors);
        Assert.Empty(plan.Parts);
        Assert.Contains("invertida", plan.Errors[0]);
    }

    [Fact]
    public void Range_com_pagina_inexistente_diz_o_total_do_documento()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.Range, range: "1-10, 501"), 500);

        Assert.True(plan.HasErrors);
        Assert.Contains("500", string.Join(" ", plan.Errors));
    }

    // ===================== Fixo / um por página =====================

    [Fact]
    public void Blocos_de_tres_paginas()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.FixedSize, pagesPerFile: 3), 10);

        Assert.False(plan.HasErrors);
        Assert.Equal(4, plan.PartCount);
        Assert.Equal(3, plan.Parts[0].PageCount);
        Assert.Equal(1, plan.Parts[3].PageCount);
        Assert.Equal(10, plan.Parts[3].FirstPage);
    }

    [Fact]
    public void Uma_pagina_por_arquivo()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.OnePerPage), 5);

        Assert.False(plan.HasErrors);
        Assert.Equal(5, plan.PartCount);
        Assert.All(plan.Parts, p => Assert.Equal(1, p.PageCount));
    }

    [Fact]
    public void Zero_paginas_por_arquivo_e_recusado()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.FixedSize, pagesPerFile: 0), 10);

        Assert.True(plan.HasErrors);
    }

    // ===================== Nomes =====================

    [Fact]
    public void Zero_padding_faz_a_ordem_alfabetica_ser_a_ordem_das_paginas()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.OnePerPage), 500);

        Assert.Equal("documento_parte_001.pdf", plan.Parts[0].FileName);
        Assert.Equal("documento_parte_500.pdf", plan.Parts[^1].FileName);

        var names = plan.Parts.Select(p => p.FileName).ToList();
        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal), names);
    }

    [Fact]
    public void Padrao_sem_extensao_recebe_pdf()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.OnePerPage, pattern: "parte_{n}"), 3);

        Assert.Equal("parte_01.pdf", plan.Parts[0].FileName);
    }

    // ===================== MAX_PATH =====================

    [Fact]
    public void Caminho_acima_do_limite_do_windows_e_recusado_antes_de_comecar()
    {
        var longDirectory = Path.Combine(_dir, new string('d', 200));
        var options = new SplitOptions(SplitMode.OnePerPage, longDirectory);

        var plan = SplitPlanner.Plan(options, 3);

        Assert.True(plan.HasErrors);
        Assert.Contains("limite do Windows", plan.Errors[0]);
        Assert.Empty(plan.Parts);
    }

    [Fact]
    public void Caminho_dentro_do_limite_nao_e_recusado()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.OnePerPage), 3);

        Assert.False(plan.HasErrors);
        Assert.All(plan.Parts, p =>
            Assert.True(Path.Combine(_dir, p.FileName).Length <= SplitPlanner.MaxPathLength));
    }

    [Fact]
    public void Caminho_final_cabe_mas_estagio_estoura_e_recusado()
    {
        // O arquivo é gravado primeiro no diretório de estágio (dentro do
        // destino), que tem um prefixo fixo; se só o destino final couber, a
        // gravação falha no meio do lote. O planner tem de pegar isto também
        // (armadilha 4, reforço).
        const string fileName = "p_001.pdf"; // 8 caracteres (padrão "p_{n}.pdf")
        var targetFinal = SplitPlanner.MaxPathLength - 1; // 258: dentro do limite final
        var padLength = targetFinal - (_dir.Length + fileName.Length + 2);
        Assert.True(padLength > 0, $"diretório temporário grande demais para o teste ({_dir.Length})");

        var outputDirectory = Path.Combine(_dir, new string('d', padLength));
        var plan = SplitPlanner.Plan(
            new SplitOptions(SplitMode.OnePerPage, outputDirectory, "p_{n}.pdf"), 3);

        Assert.True(plan.HasErrors);
        Assert.Contains("estágio", string.Join(" ", plan.Errors));
        Assert.Empty(plan.Parts);
    }

    [Fact]
    public void Padrao_sem_token_de_unicidade_e_recusado()
    {
        // Padrão sem {n} nem {titulo} que diferencie → todas as partes com o
        // mesmo nome. Armadilha 7: colisão DENTRO da operação. O planner recusa.
        var plan = SplitPlanner.Plan(Options(SplitMode.OnePerPage, pattern: "fixo.pdf"), 3);

        Assert.True(plan.HasErrors);
        Assert.Contains("nomes repetidos", string.Join(" ", plan.Errors));
    }

    // ===================== Sobrescrita =====================

    [Fact]
    public void Arquivo_que_ja_existe_aparece_para_confirmacao()
    {
        File.WriteAllText(Path.Combine(_dir, "documento_parte_01.pdf"), "x");

        var plan = SplitPlanner.Plan(Options(SplitMode.OnePerPage), 3);

        Assert.False(plan.HasErrors);
        Assert.Single(plan.ExistingPaths);
        Assert.True(plan.NeedsOverwriteConfirmation);
        Assert.Contains("1 arquivo(s) já existem", string.Join(" ", plan.Warnings));
    }

    // ===================== Bookmark =====================

    private static List<PdfBookmark> Marcadores(params (int Level, string Title, int? Page)[] items) =>
        items.Select(i => new PdfBookmark(i.Level, i.Title, i.Page)).ToList();

    [Fact]
    public void Bookmark_abre_um_arquivo_por_marcador_de_nivel_1()
    {
        var marks = Marcadores(
            (1, "Capítulo 1", 0),
            (1, "Capítulo 2", 2),
            (2, "Seção 2.1", 3));

        var plan = SplitPlanner.Plan(
            Options(SplitMode.Bookmark, pattern: "{n}_{titulo}.pdf"), 6, marks);

        Assert.False(plan.HasErrors);
        Assert.Equal(2, plan.PartCount);
        Assert.Equal("01_Capítulo 1.pdf", plan.Parts[0].FileName);
        Assert.Equal("02_Capítulo 2.pdf", plan.Parts[1].FileName);
    }

    [Fact]
    public void Bookmark_inclui_as_paginas_anteriores_ao_primeiro_marcador()
    {
        var marks = Marcadores((1, "Capítulo 1", 1), (1, "Capítulo 2", 3));

        var plan = SplitPlanner.Plan(Options(SplitMode.Bookmark), 6, marks);

        // A primeira parte começa na página 1: página nenhuma é perdida.
        Assert.Equal(1, plan.Parts[0].FirstPage);
        Assert.Equal(3, plan.Parts[0].LastPage);
        Assert.Equal(4, plan.Parts[1].FirstPage);
        Assert.Equal(6, plan.Parts[1].LastPage);
    }

    [Fact]
    public void Bookmark_sem_destino_nao_abre_arquivo_vazio()
    {
        var marks = Marcadores((1, "Capítulo 1", 0), (1, "Órfão", null));

        var plan = SplitPlanner.Plan(Options(SplitMode.Bookmark), 6, marks);

        Assert.False(plan.HasErrors);
        Assert.Single(plan.Parts);
        Assert.Contains("sem destino válido", string.Join(" ", plan.Warnings));
    }

    [Fact]
    public void Dois_bookmarks_com_titulos_iguais_geram_dois_arquivos()
    {
        var marks = Marcadores((1, "Capítulo", 0), (1, "Capítulo", 3));

        var plan = SplitPlanner.Plan(
            Options(SplitMode.Bookmark, pattern: "{titulo}.pdf"), 6, marks);

        Assert.Equal(2, plan.PartCount);
        Assert.Equal("Capítulo.pdf", plan.Parts[0].FileName);
        Assert.Equal("Capítulo (2).pdf", plan.Parts[1].FileName);
    }

    [Fact]
    public void Titulo_com_caractere_invalido_vira_nome_valido()
    {
        var marks = Marcadores((1, "Relatório: 2024/12 *final*?", 0));

        var plan = SplitPlanner.Plan(
            Options(SplitMode.Bookmark, pattern: "{titulo}.pdf"), 6, marks);

        var name = plan.Parts[0].FileName;
        Assert.DoesNotContain('/', name);
        Assert.DoesNotContain(':', name);
        Assert.DoesNotContain('*', name);
        Assert.DoesNotContain('?', name);
    }

    [Fact]
    public void Dois_marcadores_na_mesma_pagina_nao_geram_parte_vazia()
    {
        var marks = Marcadores((1, "A", 0), (1, "B", 0), (1, "C", 3));

        var plan = SplitPlanner.Plan(Options(SplitMode.Bookmark), 6, marks);

        Assert.Equal(2, plan.PartCount);
        Assert.Contains("mesma página", string.Join(" ", plan.Warnings));
    }

    [Fact]
    public void Documento_sem_marcadores_e_recusado_com_motivo()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.Bookmark), 6, []);

        Assert.True(plan.HasErrors);
        Assert.Contains("não tem marcadores", plan.Errors[0]);
    }

    [Fact]
    public void Nivel_2_quando_pedido_abre_arquivo()
    {
        var marks = Marcadores((1, "Capítulo 1", 0), (2, "Seção 1.1", 2));

        var plan = SplitPlanner.Plan(
            Options(SplitMode.Bookmark, bookmarkLevel: 2), 6, marks);

        Assert.Equal(2, plan.PartCount);
    }

    // ===================== Estado da fonte =====================

    [Fact]
    public void Edicao_nao_salvada_e_avisada()
    {
        var options = Options(SplitMode.OnePerPage) with { SourceHasUnsavedEdits = true };

        var plan = SplitPlanner.Plan(options, 3);

        Assert.Contains("edições não salvas", string.Join(" ", plan.Warnings));
    }

    [Fact]
    public void Documento_sem_paginas_e_recusado()
    {
        var plan = SplitPlanner.Plan(Options(SplitMode.OnePerPage), 0);

        Assert.True(plan.HasErrors);
    }

    [Fact]
    public void Diretorio_vazio_e_recusado()
    {
        var plan = SplitPlanner.Plan(new SplitOptions(SplitMode.OnePerPage, "  "), 3);

        Assert.True(plan.HasErrors);
        Assert.Contains("diretório de destino", plan.Errors[0]);
    }
}
