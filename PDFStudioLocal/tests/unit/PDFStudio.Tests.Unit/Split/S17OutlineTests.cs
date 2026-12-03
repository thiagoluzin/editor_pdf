using System.Text;
using PDFStudio.Core.Split;
using Xunit;

namespace PDFStudio.Tests.Unit.Split;

/// <summary>
/// S17 — leitura de marcadores com resolução de destinos nomeados (armadilha 2).
/// </summary>
/// <remarks>
/// O perigo deste modo não é dar erro: é devolver "documento sem marcadores"
/// porque o <c>/Dest</c> era um nome. Os três primeiros testes cobrem as três
/// formas de destino que existem.
/// </remarks>
public class S17OutlineTests : IDisposable
{
    private readonly string _dir;

    public S17OutlineTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"s17-outline-{Guid.NewGuid():N}");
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

    private string Bookmarked()
    {
        var path = Path.Combine(_dir, "marcadores.pdf");
        File.WriteAllBytes(path, S17Fixtures.BookmarkedPdf());
        return path;
    }

    [Fact]
    public void StringNameTreeKeysAndIndirectActionsResolveToTheRightPages()
    {
        var path = Path.Combine(_dir, "destinos.pdf");
        var data = S17Fixtures.Build(new Dictionary<int, string>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R/Outlines 16 0 R/Names<</Dests 17 0 R>>>>",
            [2] = "<</Type/Pages/Kids[3 0 R 4 0 R 5 0 R 6 0 R 7 0 R 8 0 R]/Count 6>>",
            [15] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            [16] = "<</Type/Outlines/First 18 0 R/Last 19 0 R/Count 2>>",
            [17] = "<</Names [(intro) [4 0 R /Fit] <FEFF00C1> [7 0 R /XYZ null null null]]>>",
            [18] = "<</Title (Introdução)/Parent 16 0 R/Next 19 0 R/Dest (intro)>>",
            [19] = "<</Title <FEFF00C1>/Parent 16 0 R/Prev 18 0 R/A 20 0 R>>",
            [20] = "<</S/GoTo/D <FEFF00C1>>>"
        });
        File.WriteAllBytes(path, data);
        var outline = PdfOutlineReader.ReadFile(path);
        Assert.Empty(outline.Warnings);
        Assert.Collection(outline.Items,
            n => { Assert.Equal("Introdução", n.Title); Assert.Equal(2, n.OneBasedPage); },
            n => { Assert.Equal("Á", n.Title); Assert.Equal(5, n.OneBasedPage); });
    }

    [Fact]
    public void NavigationReadsTheIndexWithoutAllocatingTheLargeImageStream()
    {
        var path = Bookmarked();
        var original = PdfOutlineReader.ReadFile(path);
        var source = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        var previous = long.Parse(source[(source.LastIndexOf("startxref", StringComparison.Ordinal) + 9)..].Split("%%EOF")[0].Trim());
        const int length = 64 * 1024 * 1024;
        using (var file = new FileStream(path, FileMode.Append, FileAccess.Write))
        {
            var offset = file.Position;
            file.Write(Encoding.ASCII.GetBytes($"28 0 obj\n<< /Length {length} >>\nstream\n"));
            file.Seek(length, SeekOrigin.Current);
            file.Write("\nendstream\nendobj\n"u8);
            var xref = file.Position;
            file.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant(
                $"xref\n28 1\n{offset:D10} 00000 n \ntrailer\n<</Size 29 /Root 1 0 R /Prev {previous}>>\nstartxref\n{xref}\n%%EOF\n")));
        }
        var start = GC.GetAllocatedBytesForCurrentThread();
        var result = PdfOutlineReader.ReadFile(path);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(original.Items, result.Items);
        Assert.InRange(allocated, 0, length / 4);
    }

    [Fact]
    public void Le_os_marcadores_do_arquivo()
    {
        var outline = PdfOutlineReader.ReadFile(Bookmarked());

        Assert.False(outline.IsEmpty);
        Assert.Equal(7, outline.Items.Count);
    }

    [Fact]
    public void Destino_direto_resolve_para_a_pagina()
    {
        var outline = PdfOutlineReader.ReadFile(Bookmarked());
        var first = outline.Items[0];

        Assert.Equal("Capítulo 1", first.Title);
        Assert.Equal(0, first.PageIndex);
        Assert.Equal(1, first.OneBasedPage);
    }

    [Fact]
    public void Acao_goto_com_destino_nomeado_em_Dests_resolve()
    {
        // /A << /S /GoTo /D /sec2 >> com /sec2 em /Dests do catálogo (PDF 1.1).
        var outline = PdfOutlineReader.ReadFile(Bookmarked());
        var item = Assert.Single(outline.Items, b => b.Title == "Capítulo 2");

        Assert.Equal(2, item.PageIndex);
        Assert.Equal(3, item.OneBasedPage);
    }

    [Fact]
    public void Destino_nomeado_em_arvore_de_nomes_resolve()
    {
        // /Dest /sec3 com /sec3 numa árvore /Names /Dests com /Kids (PDF 1.2+).
        var outline = PdfOutlineReader.ReadFile(Bookmarked());
        var item = Assert.Single(outline.Items, b => b.Title == "Capítulo 3");

        Assert.Equal(4, item.PageIndex);
        Assert.Equal(5, item.OneBasedPage);
    }

    [Fact]
    public void Titulo_em_utf16be_e_decodificado()
    {
        // O título está escrito como <FEFF0043...> — é o que um gerador real
        // produz. Sem decodificar, o nome do arquivo sairia em ideogramas.
        var outline = PdfOutlineReader.ReadFile(Bookmarked());

        Assert.Contains(outline.Items, b => b.Title == "Capítulo 3");
    }

    [Fact]
    public void Parenteses_escapados_no_titulo_sao_lidos()
    {
        var outline = PdfOutlineReader.ReadFile(Bookmarked());

        Assert.Contains(outline.Items, b => b.Title == "Capítulo 1 (continuação)");
    }

    [Fact]
    public void Filho_aparece_como_nivel_2()
    {
        var outline = PdfOutlineReader.ReadFile(Bookmarked());
        var child = Assert.Single(outline.Items, b => b.Title == "Seção 2.1");

        Assert.Equal(2, child.Level);
        Assert.Equal(3, child.PageIndex);

        // E "nível 1" é recorte explícito: o filho não está nele.
        Assert.DoesNotContain(outline.OfLevel(1), b => b.Title == "Seção 2.1");
        Assert.Equal(6, outline.OfLevel(1).Count);
    }

    [Fact]
    public void Marcador_sem_destino_vira_aviso_e_nao_excecao()
    {
        var outline = PdfOutlineReader.ReadFile(Bookmarked());
        var orphan = Assert.Single(outline.Items, b => b.Title == "Capítulo sem destino");

        Assert.False(orphan.Resolves);
        Assert.Null(orphan.PageIndex);
        Assert.Contains(outline.Warnings, w => w.Contains("Capítulo sem destino"));
    }

    [Fact]
    public void Arvore_de_paginas_da_o_indice_certo()
    {
        // Cada marcador do fixture aponta para uma página distinta; se o índice
        // estivesse deslocado de uma posição, ao menos um destes falharia.
        var outline = PdfOutlineReader.ReadFile(Bookmarked());

        Assert.Equal(
            [1, 2, 3, 5, 6],
            outline.Items.Where(b => b.Resolves && b.Level == 1)
                .Select(b => b.OneBasedPage!.Value)
                .OrderBy(p => p)
                .ToArray());
    }

    [Fact]
    public void Documento_sem_outlines_devolve_lista_vazia_sem_aviso_de_erro()
    {
        var path = Path.Combine(_dir, "sem-marcadores.pdf");
        File.WriteAllBytes(path, S17Fixtures.Build(new Dictionary<int, string>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [15] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
        }));

        var outline = PdfOutlineReader.ReadFile(path);

        Assert.True(outline.IsEmpty);
    }

    [Fact]
    public void Numero_de_objeto_nao_confunde_com_outro_que_o_contem()
    {
        // "3 0 obj" casa dentro de "13 0 obj": sem a validação do caractere
        // anterior, o leitor devolveria o dicionário errado e o índice da
        // página sairia trocado. O fixture tem 27 objetos, então o 3 e o 13
        // coexistem — e o marcador da página 1 continua resolvendo para 0.
        var outline = PdfOutlineReader.ReadFile(Bookmarked());

        Assert.Equal(0, outline.Items[0].PageIndex);
    }

    [Fact]
    public void Objeto_redefinido_por_incremental_update_e_o_que_vale()
    {
        var path = Path.Combine(_dir, "incrementado.pdf");
        var bytes = S17Fixtures.BookmarkedPdf();

        // Reanexa uma segunda definição do marcador 21 apontando para a página 6.
        var append = Encoding.Latin1.GetBytes("21 0 obj\n<</Title (Capítulo 1)/Parent 16 0 R/Next 22 0 R/Dest [8 0 R /Fit]>>\nendobj\n");
        File.WriteAllBytes(path, bytes.Concat(append).ToArray());

        var outline = PdfOutlineReader.ReadFile(path);
        var first = outline.Items[0];

        Assert.Equal(5, first.PageIndex);
    }
}
