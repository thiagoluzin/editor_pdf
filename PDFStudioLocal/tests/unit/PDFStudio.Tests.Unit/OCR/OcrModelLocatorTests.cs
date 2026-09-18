using PDFStudio.OCR;

namespace PDFStudio.Tests.Unit.OCR;

/// <summary>
/// O localizador de modelos do OCR numa maquina instalada (S20b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que testar a procura e nao so a carga.</b> O
/// <see cref="OcrModelSet"/> ja era testado (S19) — o que nunca foi testado e
/// <b>onde</b> os modelos sao procurados. E esse o furo que a S26 vai abrir: o
/// instalador poe <c>models\</c> ao lado do executavel, e o unico caminho que o
/// codigo conhecia era <c>AppPaths.ModelsDirectory</c> (em <c>%LOCALAPPDATA%</c>),
/// que numa maquina limpa esta vazio. Sem teste, o OCR reportaria
/// "indisponivel" exatamente na maquina que o instalador provisionou.
/// </para>
/// <para>
/// <b>Os "modelos" daqui sao arquivos vazios com os nomes certos.</b>
/// <see cref="OcrModelSet.TryFromDirectory"/> exige apenas que os quatro
/// <b>existem</b> — o SHA256 (<see cref="OcrModelSet.Verify"/>) nao entra no
/// caminho quente. O que este teste quer provar e a procura em disco, e para
/// isso os nomes bastam: hashear 14 MB aqui custaria segundos por teste e nao
/// mediria nada que o localizador decidiu.
/// </para>
/// </remarks>
public sealed class OcrModelLocatorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s20b-modelos-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Diretorio temporario preso por varredura de antivírus: nao e falha do teste.
        }
    }

    [Fact]
    public void Candidatos_SobeDoDiretorioBaseAteARaiz()
    {
        var baseDir = Path.Combine(_dir, "app");
        var candidatos = OcrModelLocator.Candidatos(baseDir);

        // O primeiro e o mais provavel (ao lado do executavel); os outros sao os
        // ancestrais, que cobrem o "rodando de dentro de bin\Release\net10.0".
        Assert.Equal(Path.Combine(baseDir, OcrModelLocator.PastaModelos, OcrModelLocator.PastaOcr), candidatos[0]);
        Assert.Equal(Path.Combine(_dir, OcrModelLocator.PastaModelos, OcrModelLocator.PastaOcr), candidatos[1]);
        Assert.All(candidatos, c => Assert.EndsWith(Path.Combine("models", "ocr"), c));
    }

    [Fact]
    public void Candidatos_PoemOsExtrasNoFimENaOrdemDada()
    {
        var extras = new[] { @"C:\primeiro\extra", @"C:\segundo\extra" };

        var candidatos = OcrModelLocator.Candidatos(Path.Combine(_dir, "app"), extras);

        // "No fim" importa: o extra e o caminho legado (%LOCALAPPDATA%), que so
        // deve ser usado quando nao ha nada ao lado do executavel.
        Assert.Equal(extras, candidatos.TakeLast(2));
    }

    [Fact]
    public void Candidatos_IgnoraExtrasVazios()
    {
        var candidatos = OcrModelLocator.Candidatos(
            Path.Combine(_dir, "app"), ["", "   ", @"C:\extra\valido"]);

        Assert.Equal(@"C:\extra\valido", candidatos[^1]);
        Assert.All(candidatos, c => Assert.False(string.IsNullOrWhiteSpace(c)));
    }

    [Fact]
    public void Candidatos_AceitaListaDeExtrasNula()
    {
        // AppPaths.ModelsDirectory nunca e nulo, mas quem chama pode passar uma
        // lista montada de configuracao — e um caminho vazio nao pode virar um
        // candidato, senao o localizador "acha" o diretorio de trabalho atual.
        var semExtras = OcrModelLocator.Candidatos(Path.Combine(_dir, "app"));

        Assert.Equal(semExtras, OcrModelLocator.Candidatos(Path.Combine(_dir, "app"), null));
    }

    [Fact]
    public void Localizar_AchaOsModelosAoLadoDoExecutavel()
    {
        var esperado = Path.Combine(_dir, "app", "models", "ocr");
        CriarModelos(esperado);

        var disponibilidade = OcrModelLocator.Localizar(Path.Combine(_dir, "app"));

        Assert.True(disponibilidade.Disponivel, disponibilidade.Motivo);
        Assert.Equal(esperado, disponibilidade.Caminho);
        Assert.NotNull(disponibilidade.Modelos);
        Assert.Contains(esperado, disponibilidade.Motivo);
    }

    [Fact]
    public void Localizar_SobeAteOAncestralQueTemOsModelos()
    {
        // O caso real: o modelo foi copiado para a raiz da instalacao e o
        // processo roda de bin\Release\net10.0, quatro niveis abaixo.
        var esperado = Path.Combine(_dir, "models", "ocr");
        CriarModelos(esperado);

        var disponibilidade = OcrModelLocator.Localizar(
            Path.Combine(_dir, "app", "bin", "Release", "net10.0"));

        Assert.True(disponibilidade.Disponivel, disponibilidade.Motivo);
        Assert.Equal(esperado, disponibilidade.Caminho);
    }

    [Fact]
    public void Localizar_UsaOExtraQuandoOBaseNaoTemNada()
    {
        // O caminho legado de %LOCALAPPDATA%: continua funcionando para quem ja
        // baixou os modelos antes de existir instalador.
        var extra = Path.Combine(_dir, "localappdata", "models");
        CriarModelos(extra);

        var disponibilidade = OcrModelLocator.Localizar(
            Path.Combine(_dir, "app"), [extra]);

        Assert.True(disponibilidade.Disponivel, disponibilidade.Motivo);
        Assert.Equal(extra, disponibilidade.Caminho);
    }

    [Fact]
    public void Localizar_SemModelos_FicaIndisponivelEDizOndeProcurou()
    {
        var procurado = Path.Combine(_dir, "vazio", "models", "ocr");

        var disponibilidade = OcrModelLocator.Localizar(Path.Combine(_dir, "vazio"));

        Assert.False(disponibilidade.Disponivel);
        Assert.Null(disponibilidade.Caminho);
        Assert.Null(disponibilidade.Modelos);

        // Um "OCR indisponivel" que nao diz onde procurou manda o usuario cacar
        // um problema que ele nao tem como ver — e na maquina limpa da S26 e
        // exatamente isso que vai aparecer na tela.
        Assert.Contains(procurado, disponibilidade.Motivo);
        Assert.NotEmpty(disponibilidade.Procurados);
        Assert.All(disponibilidade.Procurados, p => Assert.False(string.IsNullOrWhiteSpace(p)));
    }

    /// <summary>
    /// Cria uma pasta de modelos com os quatro nomes que
    /// <see cref="OcrModelSet.TryFromDirectory"/> exige.
    /// </summary>
    private static void CriarModelos(string diretorio)
    {
        Directory.CreateDirectory(diretorio);

        string[] nomes =
        [
            OcrModelSet.DetectionFileName,
            OcrModelSet.RecognitionFileName,
            OcrModelSet.ClassificationFileName,
            OcrModelSet.RecognitionKeysFileName,
        ];

        foreach (var nome in nomes)
        {
            File.WriteAllText(
                Path.Combine(diretorio, nome),
                "arquivo de teste: o localizador so confere que o arquivo existe.");
        }
    }
}
