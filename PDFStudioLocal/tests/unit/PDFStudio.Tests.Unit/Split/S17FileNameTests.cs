using PDFStudio.Core.Split;
using Xunit;

namespace PDFStudio.Tests.Unit.Split;

/// <summary>
/// S17 — título de marcador → nome de arquivo (armadilhas 3 e 7).
/// </summary>
public class S17FileNameTests
{
    [Theory]
    [InlineData("Relatório: 2024/12 *final*?", "Relatório- 2024-12 -final-")]
    [InlineData("A/B", "A-B")]
    [InlineData("saida\\local", "saida-local")]
    [InlineData("a<b>c|d\"e", "a-b-c-d-e")]
    public void Caractere_invalido_do_windows_vira_separador(string title, string expected)
    {
        Assert.Equal(expected, FileNameSanitizer.Sanitize(title));
    }

    [Fact]
    public void Nome_reservado_do_windows_nao_sobrevive()
    {
        Assert.Equal("_CON", FileNameSanitizer.Sanitize("CON"));
        Assert.Equal("_NUL", FileNameSanitizer.Sanitize("NUL"));
        Assert.Equal("_com1", FileNameSanitizer.Sanitize("com1"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Titulo_vazio_tem_nome_de_reserva(string? title)
    {
        Assert.Equal(FileNameSanitizer.FallbackName, FileNameSanitizer.Sanitize(title));
    }

    [Fact]
    public void Ponto_e_espaco_no_fim_saem()
    {
        // O Windows apaga em silêncio: dois títulos diferentes colidiriam.
        Assert.Equal("Capitulo 1", FileNameSanitizer.Sanitize("Capitulo 1. "));
    }

    [Fact]
    public void Caractere_de_controle_sai()
    {
        Assert.Equal("ab-cd", FileNameSanitizer.Sanitize("ab\ncd"));
    }

    [Fact]
    public void Repeticao_de_invalido_nao_vira_chuva_de_separador()
    {
        Assert.Equal("a-b", FileNameSanitizer.Sanitize("a///b"));
    }

    [Fact]
    public void Titulo_longo_e_cortado_no_teto()
    {
        var name = FileNameSanitizer.Sanitize(new string('x', 300));

        Assert.Equal(FileNameSanitizer.MaxLength, name.Length);
    }

    [Fact]
    public void Dois_titulos_iguais_geram_dois_nomes()
    {
        // Colisão DENTRO da operação: o arquivo ainda não existe no disco,
        // então "já existe?" não pega. É por isso que a deduplicação vive no
        // planejamento (armadilha 7).
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var first = FileNameSanitizer.Deduplicate("Capítulo", used);
        var second = FileNameSanitizer.Deduplicate("Capítulo", used);

        Assert.Equal("Capítulo", first);
        Assert.Equal("Capítulo (2)", second);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Titulo_de_marcador_real_do_fixture_e_utilizavel()
    {
        var name = FileNameSanitizer.Sanitize("Relatório: 2024/12 *final*?");

        Assert.DoesNotContain('/', name);
        Assert.DoesNotContain(':', name);
        Assert.DoesNotContain('*', name);
        Assert.DoesNotContain('?', name);
    }
}
