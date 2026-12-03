using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S14 — resolução de fonte: métricas medidas, cobertura de glifo, NFC e a
/// política de licença (<c>fsType</c>).
/// </summary>
public class FontResolverTests
{
    // ------------------------------------------------------- métrica (nº 4) --

    private static FontMetrics Metrics(double n = 500, double o = 550, double x = 500, double cap = 700) =>
        new(n, o, x, cap, 900, -200);

    [Fact]
    public void Distancia_MetricasIguais_EhZero()
    {
        Assert.Equal(0.0, Metrics().DistanceTo(Metrics()));
    }

    [Fact]
    public void Distancia_MetricasDivergentes_EhRelativa()
    {
        // So o avanco do 'n' muda, de 500 para 550. O denominador e o MAIOR dos
        // dois — a medida e simetrica, senao "A em relacao a B" e "B em relacao
        // a A" dariam numeros diferentes. Logo 50/550 = 9,09%, nao 10%.
        var distance = Metrics().DistanceTo(Metrics(n: 550));

        Assert.Equal(50.0 / 550.0, distance, 6);
    }

    [Fact]
    public void DistanciaAcimaDaTolerancia_NaoECompativel()
    {
        // 10% > tolerancia de 2%: trocar essa fonte reflui a linha
        // (armadilha nº 1). E motivo de recusa, nao de aviso.
        Assert.True(Metrics().DistanceTo(Metrics(n: 550)) > FontResolver.MetricTolerance);
    }

    // ------------------------------------------------------- licença (nº 3) --

    [Theory]
    [InlineData(FontEmbeddingPolicy.RestrictedLicense, "restrita")]
    [InlineData(FontEmbeddingPolicy.PreviewAndPrint, "preview")]
    [InlineData(FontEmbeddingPolicy.BitmapEmbeddingOnly, "bitmap")]
    public void FsTypeQueProibe_RecusaEmbedding(ushort fsType, string EsperadoNoMotivo)
    {
        var verdict = FontEmbeddingPolicy.Evaluate(fsType);

        Assert.False(verdict.Allowed);
        Assert.NotNull(verdict.Reason);
        Assert.Contains(EsperadoNoMotivo, verdict.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FsTypeZero_PermiteEmbedding()
    {
        var verdict = FontEmbeddingPolicy.Evaluate((ushort)0x0000);

        Assert.True(verdict.Allowed);
    }

    [Fact]
    public void FsTypeEditavel_PermiteEmbedding()
    {
        var verdict = FontEmbeddingPolicy.Evaluate(FontEmbeddingPolicy.Editable);

        Assert.True(verdict.Allowed);
        Assert.Equal(FontEmbeddingPolicy.Editable, verdict.FsType);
    }

    [Fact]
    public void SemArquivoDaFonte_RecusaPorNaoPoderVerificar()
    {
        // Nao achou o arquivo nao e "pode": e nao ha como afirmar que a licenca
        // permite. O unico lado seguro da duvida e recusar.
        var verdict = FontEmbeddingPolicy.Evaluate((string?)null);

        Assert.False(verdict.Allowed);
        Assert.Contains("nao localizado", verdict.Reason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadFsType_LeOTipoDeFonteDeUmSfntSintetico()
    {
        // sfnt minimo: cabecalho (12 bytes) + 1 registro de tabela (16) +
        // tabela OS/2 com fsType no offset 8. Sem depender de fonte instalada.
        var bytes = BuildSfnt(os2FsType: FontEmbeddingPolicy.RestrictedLicense);

        var lido = FontEmbeddingPolicy.ReadFsType(bytes);

        Assert.Equal(FontEmbeddingPolicy.RestrictedLicense, lido!.Value);
    }

    [Fact]
    public void ReadFsType_DeColecaoTtc_DevolveNulo()
    {
        // 'ttcf' (TrueType Collection) nao tem o diretorio no offset 0; devolver
        // nulo e o que faz a politica recusar em vez de ler lixo.
        var bytes = BuildSfnt(FontEmbeddingPolicy.RestrictedLicense);
        bytes[0] = (byte)'t';
        bytes[1] = (byte)'t';
        bytes[2] = (byte)'c';
        bytes[3] = (byte)'f';

        Assert.Null(FontEmbeddingPolicy.ReadFsType(bytes));
    }

    private static byte[] BuildSfnt(ushort os2FsType)
    {
        const int headerLength = 12;
        const int recordLength = 16;
        const int tableOffset = headerLength + recordLength;

        var bytes = new byte[tableOffset + 16];

        // sfntVersion (0x00010000) e numTables = 1.
        bytes[4] = 0;
        bytes[5] = 1;

        // Registro: tag 'OS/2' + checksum + offset + length.
        "OS/2"u8.CopyTo(bytes.AsSpan(headerLength, 4));
        bytes[headerLength + 8] = 0;
        bytes[headerLength + 9] = 0;
        bytes[headerLength + 10] = 0;
        bytes[headerLength + 11] = (byte)tableOffset;

        // fsType fica no offset 8 da tabela OS/2.
        bytes[tableOffset + 8] = (byte)((os2FsType >> 8) & 0xFF);
        bytes[tableOffset + 9] = (byte)(os2FsType & 0xFF);

        return bytes;
    }

    // ------------------------------------------- cobertura e NFC (nº 5, nº 10) --

    [Fact]
    public void Cedilha_ResolveUmaFonteQueTemOGlyfo()
    {
        var resolver = new FontResolver(new StubLocator());

        var substitution = resolver.Resolve(Font("Helvetica"), "conceição");

        // Guarda de vacuidade: se nenhuma fonte do host cobrir 'ç', o teste
        // falha em vez de passar sem medir.
        Assert.NotNull(substitution);
        Assert.False(string.IsNullOrWhiteSpace(substitution.UsedFamily));
        Assert.NotEqual(0.0, substitution.UsedMetrics.AdvanceOfN);
    }

    [Fact]
    public void Cedilha_PrecompostaEComposta_DaoOMesmoResultado()
    {
        // Armadilha nº 5: 'ç' pode chegar como U+00E7 ou como 'c' + U+0327.
        // Normalizado para NFC, os dois tem de escolher a MESMA fonte — senao
        // o resultado muda conforme o teclado de quem digitou.
        var resolver = new FontResolver(new StubLocator());
        var font = Font("Helvetica");

        var precomposta = resolver.Resolve(font, "c\u00E7");      // ç
        var composta = resolver.Resolve(font, "c\u0063\u0327");   // c + cedilha

        Assert.NotNull(precomposta);
        Assert.NotNull(composta);
        Assert.Equal(precomposta.UsedFamily, composta.UsedFamily);
    }

    [Fact]
    public void ResolucaoRepetida_EscolheAMesmaFonte()
    {
        // Armadilha nº 12: sem isso, reabrir e editar de novo pode escolher
        // outra fonte e o resultado muda entre sessoes.
        var resolver = new FontResolver(new StubLocator());
        var font = Font("Helvetica");

        var primeira = resolver.Resolve(font, "conceição");
        var segunda = resolver.Resolve(font, "conceição");

        Assert.NotNull(primeira);
        Assert.NotNull(segunda);
        Assert.Equal(primeira.UsedFamily, segunda.UsedFamily);
        Assert.Equal(primeira.MetricDistance, segunda.MetricDistance, 9);
        Assert.Equal(primeira.Source, segunda.Source);
    }

    [Fact]
    public void LocalizadorQueNaoAchaArquivo_BloqueiaEmbedding()
    {
        var resolver = new FontResolver(new StubLocator());

        var substitution = resolver.Resolve(Font("Helvetica"), "conceição");

        Assert.NotNull(substitution);
        Assert.False(substitution.EmbeddingAllowed);
        Assert.Contains("nao localizado", substitution.EmbeddingBlockReason!, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------- integração no motor --

    [Fact]
    public void GlifoAusente_CarregaASubstituicaoNoPlano()
    {
        // '世' nao existe em WinAnsi: o motor detecta o glifo ausente e consulta
        // o resolvedor. Com resolvedor de teste, a escolha e deterministica —
        // nao depende das fontes instaladas no host.
        var obj = new TextObject
        {
            Id = "p0/t0",
            PageIndex = 0,
            BoundingBox = new ModelBounds(0, 0, 200, 20),
            TransformMatrix = ModelMatrix.FromValues(10, 0, 0, 10, 0, 2),
            SourceStreamId = "p0/c0",
            OriginalText = "x",
            CurrentText = "x",
            Confidence = 1.0,
            EditCapability = EditCapability.Native,
            Encoding = "WinAnsiEncoding",
            Font = Font("Helvetica"),
        };

        var engine = new TextEngine(new StubResolver());
        var plan = engine.Edit(obj, "世");

        Assert.Equal(TextEditLevel.FontReconstruction, plan.Level);
        Assert.False(plan.CanApply);
        Assert.NotNull(plan.Substitution);
        Assert.Equal("Fonte Substituta", plan.Substitution.UsedFamily);
        // Nunca se grava .notdef: o motivo tem de dizer o que faltou e o que
        // foi resolvido, nao apenas "nao deu".
        Assert.Contains("Fonte Substituta", plan.Warning!);
        Assert.Contains("ausente", plan.Warning!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(400, false)]
    [InlineData(700, false)]
    [InlineData(400, true)]
    [InlineData(700, true)]
    public void MissingGlyphSubstitutionMeasuresAndEmbedsTheOriginalArialStyle(int weight, bool italic)
    {
        var font = new FontInfo { ResourceName = "F1", BaseFont = "Arial", Subtype = "TrueType",
            Encoding = "WinAnsiEncoding", Weight = weight, IsItalic = italic };
        var choice = new FontResolver().Resolve(font, "ação");
        Assert.NotNull(choice);
        Assert.Equal("Arial", choice.UsedFamily);
        Assert.True(choice.EmbeddingAllowed);
        using var actual = SkiaSharp.SKTypeface.FromFile(choice.FontFilePath!);
        Assert.Equal(weight, actual.FontWeight);
        Assert.Equal(italic, actual.IsItalic);
        var bytes = File.ReadAllBytes(choice.FontFilePath!);
        var embedded = Assert.IsType<EmbeddedSimpleFont>(SimpleFontEmbedder.Build(choice.UsedFamily, bytes));
        Assert.Equal(actual.PostScriptName, embedded.BaseFontName);
        Assert.Equal(weight, embedded.FontWeight);
        Assert.Contains($"/FontWeight {weight}", embedded.BuildDescriptorDictionary(12));
        if (italic) Assert.True(embedded.ItalicAngle < 0);
        else Assert.Equal(0, embedded.ItalicAngle);
        using var actualFont = new SkiaSharp.SKFont(actual, 1000f) { Hinting = SkiaSharp.SKFontHinting.None,
            Subpixel = true, LinearMetrics = true };
        Assert.Equal(actualFont.MeasureText("n"), choice.UsedMetrics.AdvanceOfN);
        Assert.True(choice.IsMetricCompatible);
    }

    private static FontInfo Font(string baseFont) => new()
    {
        ResourceName = "F1",
        BaseFont = baseFont,
        Subtype = "TrueType",
        Encoding = "WinAnsiEncoding",
    };

    /// <summary>Nunca acha arquivo: exercita o lado "nao da para verificar" da política.</summary>
    private sealed class StubLocator : IFontFileLocator
    {
        public string? Locate(string family) => null;
    }

    /// <summary>Resolvedor fixo, para testar o motor sem depender do host.</summary>
    private sealed class StubResolver : IFontResolver
    {
        public FontSubstitution? Resolve(FontInfo? original, string neededText)
        {
            if (string.IsNullOrEmpty(neededText))
            {
                return null;
            }

            var metrics = new FontMetrics(500, 550, 500, 700, 900, -200);

            return new FontSubstitution(
                OriginalFamily: "Helvetica",
                UsedFamily: "Fonte Substituta",
                Source: FontSubstitutionSource.MetricEquivalent,
                Reason: "stub de teste",
                OriginalMetrics: metrics,
                UsedMetrics: metrics,
                MetricDistance: 0.0,
                IsMetricCompatible: true,
                EmbeddingAllowed: true,
                EmbeddingBlockReason: null);
        }
    }
}
