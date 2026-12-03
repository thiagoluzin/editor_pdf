using PDFStudio.Core.Split;
using Xunit;

namespace PDFStudio.Tests.Unit.Split;

/// <summary>
/// S17 — parser de faixas hostil (armadilha 1 e complemento do DoD).
/// </summary>
/// <remarks>
/// Cada teste aqui existe porque um parser permissivo gera um PDF vazio — ou
/// pela metade — sem dizer nada. O erro tem de apontar <b>onde</b> (a posição
/// do token) e <b>por quê</b> (o número da página e o total do documento).
/// </remarks>
public class S17RangeParserTests
{
    [Fact]
    public void Na_montagem_a_primeira_ocorrencia_define_a_ordem_das_paginas_sobrepostas()
    {
        var result = PageRangeParser.ParseInOrder("6-7, 3-6, 2, 1-3", 7);
        Assert.False(result.HasErrors);
        Assert.Equal(new[] { 6, 7, 3, 4, 5, 2, 1 }, result.Pages);
        Assert.Equal("6-7,3-5,2,1", result.Normalized);
        var invalid = PageRangeParser.ParseInOrder("6, 1-9", 7);
        Assert.Equal(2, Assert.Single(invalid.Errors).TokenIndex);
    }

    [Fact]
    public void Faixa_simples_devolve_as_paginas()
    {
        var result = PageRangeParser.Parse("1-10", 100);

        Assert.False(result.HasErrors);
        Assert.Equal(10, result.Pages.Count);
        Assert.Equal(1, result.Pages[0]);
        Assert.Equal(10, result.Pages[^1]);
        Assert.Equal("1-10", result.Normalized);
    }

    [Fact]
    public void Tokens_multiplos_viram_uma_faixa_cada()
    {
        var result = PageRangeParser.Parse("1-10, 15, 32-74", 100);

        Assert.False(result.HasErrors);
        Assert.Equal(3, result.Ranges.Count);
        Assert.Equal("1-10,15,32-74", result.Normalized);

        // 10 + 1 + 43 = 54 páginas, sem repetição.
        Assert.Equal(54, result.Pages.Count);
    }

    [Fact]
    public void Faixa_invertida_e_recusada()
    {
        var result = PageRangeParser.Parse("74-32", 100);

        Assert.True(result.HasErrors);
        Assert.Empty(result.Pages);
        Assert.Contains("invertida", result.Errors[0].Message);
        Assert.Contains("74-32", result.Errors[0].Message);
    }

    [Fact]
    public void Pagina_zero_e_recusada()
    {
        var result = PageRangeParser.Parse("0", 100);

        Assert.True(result.HasErrors);
        Assert.Contains("1", result.Errors[0].Message);
        Assert.Empty(result.Pages);
    }

    [Fact]
    public void Pagina_acima_do_total_diz_quantas_paginas_o_documento_tem()
    {
        var result = PageRangeParser.Parse("501", 500);

        Assert.True(result.HasErrors);
        Assert.Contains("501", result.Errors[0].Message);
        Assert.Contains("500", result.Errors[0].Message);
    }

    [Fact]
    public void Faixa_que_passa_do_fim_e_recusada()
    {
        var result = PageRangeParser.Parse("495-520", 500);

        Assert.True(result.HasErrors);
        Assert.Contains("520", result.Errors[0].Message);
    }

    [Fact]
    public void Token_vazio_e_recusado_com_a_posicao()
    {
        var result = PageRangeParser.Parse("1,,2", 100);

        Assert.True(result.HasErrors);
        Assert.Equal(2, result.Errors[0].TokenIndex);
        Assert.Contains("vazia", result.Errors[0].Message);

        // O que era válido continua valendo: recusar um token não apaga os outros.
        Assert.Equal([1, 2], result.Pages);
    }

    [Fact]
    public void Texto_que_nao_e_numero_e_recusado()
    {
        var result = PageRangeParser.Parse("abc", 100);

        Assert.True(result.HasErrors);
        Assert.Contains("abc", result.Errors[0].Message);
    }

    [Fact]
    public void Nao_e_numero_quando_tem_casa_decimal()
    {
        var result = PageRangeParser.Parse("1.5", 100);

        Assert.True(result.HasErrors);
    }

    [Fact]
    public void Numero_grande_demais_para_int_e_recusado_sem_estourar()
    {
        var result = PageRangeParser.Parse("99999999999999999999", 100);

        Assert.True(result.HasErrors);
        Assert.Empty(result.Pages);
    }

    [Fact]
    public void Sobreposicao_e_normalizada()
    {
        var result = PageRangeParser.Parse("1-10,5-15", 100);

        Assert.False(result.HasErrors);
        Assert.Single(result.Ranges);
        Assert.Equal(1, result.Ranges[0].From);
        Assert.Equal(15, result.Ranges[0].To);
    }

    [Fact]
    public void Vizinhas_nao_se_fundem()
    {
        var result = PageRangeParser.Parse("1-10,11-20", 100);

        Assert.False(result.HasErrors);

        // São duas faixas do usuário: viram dois arquivos. Fundir mudaria o
        // resultado sem ele pedir.
        Assert.Equal(2, result.Ranges.Count);
    }

    [Fact]
    public void Repeticao_exata_nao_duplica_pagina()
    {
        var result = PageRangeParser.Parse("4,4,4", 100);

        Assert.False(result.HasErrors);
        Assert.Single(result.Ranges);
        Assert.Equal([4], result.Pages);
    }

    [Fact]
    public void Espacos_ao_redor_sao_aceitos()
    {
        var result = PageRangeParser.Parse("  1 - 3 , 7 ", 100);

        Assert.False(result.HasErrors);
        Assert.Equal([1, 2, 3, 7], result.Pages);
    }

    [Fact]
    public void Entrada_vazia_e_recusada_com_o_exemplo()
    {
        var result = PageRangeParser.Parse("   ", 100);

        Assert.True(result.HasErrors);
        Assert.Contains("1-10", result.Errors[0].Message);
    }

    [Fact]
    public void Erros_sao_acumulados_e_dizem_a_posicao_de_cada_token()
    {
        var result = PageRangeParser.Parse("1-10, 0, 501, abc", 500);

        Assert.Equal(3, result.Errors.Count);
        Assert.Equal(2, result.Errors[0].TokenIndex);
        Assert.Equal(3, result.Errors[1].TokenIndex);
        Assert.Equal(4, result.Errors[2].TokenIndex);

        // O token válido continua na lista.
        Assert.Equal(10, result.Pages.Count);
    }

    [Fact]
    public void Documento_de_uma_pagina_aceita_apenas_a_pagina_1()
    {
        Assert.False(PageRangeParser.Parse("1", 1).HasErrors);
        Assert.True(PageRangeParser.Parse("2", 1).HasErrors);
    }
}
