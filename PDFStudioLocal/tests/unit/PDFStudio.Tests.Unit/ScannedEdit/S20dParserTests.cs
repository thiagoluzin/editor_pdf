using PDFStudio.DocumentModel;
using PDFStudio.ScannedEdit;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// S20d — o parser dos ajustes manuais: a fronteira texto → número da
/// armadilha 10, agora com tela para exercitá-la.
/// </summary>
/// <remarks>
/// <b>O teste de cultura não é decorativo.</b> Sob host pt-BR, o parse com a
/// cultura corrente leria "1.5" como quinze — o mutante que troca
/// <c>InvariantCulture</c> por cultura corrente <b>compila</b> e só morre sob
/// cultura de milhar ponto. Por isso o teste força ambas as culturas
/// (R4 da revisão da S27a: <c>Current</c> e <c>Default</c> reescrevem a
/// cultura da thread async).
/// </remarks>
public sealed class S20dParserTests
{
    [Fact]
    public void NumeroComPonto_ParseiaInvariante_SobAmbasAsCulturas()
    {
        foreach (var cultura in new[] { "pt-BR", "en-US" })
        {
            var anterior = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                var culturaForcada = new System.Globalization.CultureInfo(cultura);
                System.Threading.Thread.CurrentThread.CurrentCulture = culturaForcada;
                System.Threading.Thread.CurrentThread.CurrentUICulture = culturaForcada;

                var resultado = ScannedEditOptionsParser.Parse("12.5", null, "0", "-3.5");

                Assert.True(resultado.Valida, string.Join("; ", resultado.Erros));
                Assert.Equal(12.5, resultado.Options.FontSize);
                Assert.Equal(-3.5, resultado.Options.OffsetY);
            }
            finally
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = anterior;
                System.Threading.Thread.CurrentThread.CurrentUICulture = anterior;
            }
        }
    }

    [Fact]
    public void NumeroComVirgula_RecusaSemReinterpretar()
    {
        // Sob cultura com ponto decimal, "12,5" com a cultura corrente poderia
        // ler como 125 (vírgula = milhar). Recusar é a única leitura honesta.
        var resultado = ScannedEditOptionsParser.Parse("12,5", null, "0", "0");

        Assert.False(resultado.Valida);
        Assert.Contains(resultado.Erros, e => e.Contains("tamanho da fonte"));
        Assert.Null(resultado.Options.FontSize);
    }

    [Fact]
    public void CampoVazio_ViraEstimado_EOffsetsViraZero()
    {
        var resultado = ScannedEditOptionsParser.Parse(null, null, null, null);

        Assert.True(resultado.Valida);
        Assert.Null(resultado.Options.FontSize);
        Assert.Null(resultado.Options.Color);
        Assert.Equal(0, resultado.Options.OffsetX);
        Assert.Equal(0, resultado.Options.OffsetY);
        Assert.Equal(ScannedEditOptions.Default, resultado.Options);
    }

    [Fact]
    public void CorHex_ParseiaComOuSemSustenido()
    {
        var comSustenido = ScannedEditOptionsParser.Parse(null, "#7A00FF", null, null);
        var semSustenido = ScannedEditOptionsParser.Parse(null, "7a00ff", null, null);

        var esperado = new ModelColor(255, 0x7A, 0x00, 0xFF);
        Assert.Equal(esperado, comSustenido.Options.Color);
        Assert.Equal(esperado, semSustenido.Options.Color);
    }

    [Fact]
    public void CorInvalida_ErrosPorCampo_NaoDerrubaOsOutros()
    {
        var resultado = ScannedEditOptionsParser.Parse("ab", "vermelho", "1", "2");

        Assert.False(resultado.Valida);
        Assert.Contains(resultado.Erros, e => e.Contains("tamanho da fonte"));
        Assert.Contains(resultado.Erros, e => e.Contains("cor"));
        // Os campos certos parsearam — o usuário não perde o que digitou.
        Assert.Equal(1, resultado.Options.OffsetX);
        Assert.Equal(2, resultado.Options.OffsetY);
    }

    [Fact]
    public void CorComSeisCaracteresNaoHex_ErroSemLancar()
    {
        // O par (|| -> &&) deixaria passar um hex de 6 digitos invalido — e o
        // Convert.ToByte lancaria FORA do contrato "parse nunca lanca" (a
        // excecao estouraria no Prever da tela, nao como erro de campo).
        var ex = Record.Exception(
            () => ScannedEditOptionsParser.Parse(null, "abc!ef", null, null));
        Assert.Null(ex);

        var resultado = ScannedEditOptionsParser.Parse(null, "abc!ef", null, null);
        Assert.False(resultado.Valida);
        Assert.Contains(resultado.Erros, e => e.Contains("cor"));
    }

    [Fact]
    public void TamanhoNaoPositivo_Recusa()
    {
        var resultado = ScannedEditOptionsParser.Parse("0", null, null, null);

        Assert.False(resultado.Valida);
        Assert.Contains(resultado.Erros, e => e.Contains("maior que zero"));
    }

    [Fact]
    public void NumeroNaoFinito_NaN_E_Infinito_Recusados()
    {
        // double.TryParse com NumberStyles.Float pode aceitar "NaN"/"Infinity"
        // como valores especiais — e NaN escapa do gate de positivo (NaN <= 0
        // e false). O contrato do parse e "erro de campo legivel, nunca valor
        // nao-finito": SKPaint.TextSize = NaN desenha indefinido, fora do que
        // o preview mostrou.
        foreach (var texto in new[] { "NaN", "Infinity", "-Infinity" })
        {
            var resultado = ScannedEditOptionsParser.Parse(texto, null, texto, texto);

            Assert.False(resultado.Valida, $"'{texto}' deveria ser recusado");
            Assert.Contains(resultado.Erros, e => e.Contains("tamanho da fonte"));
            Assert.Null(resultado.Options.FontSize);
        }
    }

    [Fact]
    public void TemAjustes_DistingueEdicaoDeEstiloDeIdentidade()
    {
        Assert.False(ScannedEditOptionsParser.TemAjustes(ScannedEditOptions.Default));
        Assert.True(ScannedEditOptionsParser.TemAjustes(
            ScannedEditOptions.Default with { OffsetX = 1 }));
        Assert.True(ScannedEditOptionsParser.TemAjustes(
            ScannedEditOptions.Default with { FontSize = 12 }));
        Assert.True(ScannedEditOptionsParser.TemAjustes(
            ScannedEditOptions.Default with { Color = ModelColor.Black }));
    }
}
