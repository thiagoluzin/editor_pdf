using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.Unit.Contract;

/// <summary>
/// Contrato §5 — o nucleo nao faz chamada de rede.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que esta varredura existe.</b> O contrato proibe, no nucleo, "qualquer
/// chamada de rede, telemetria, conta de usuario, servidor local exposto". Ate
/// aqui isso era verificado por <c>grep</c> manual, uma vez por revisao — e o que
/// se verifica a mao nao sobrevive a proxima janela. A revisao da S19 precisou
/// provar por varredura que a linha "funciona offline" do DoD era verdadeira; a
/// prova morria ali.
/// </para>
/// <para>
/// <b>O que este teste NAO prova.</b> Ele e uma varredura de <b>tokens no
/// codigo-fonte</b>, nao uma analise de fluxo: uma chamada montada por reflexao
/// (<c>Type.GetType("System.Net.Http.HttpClient")</c>) ou escondida numa
/// dependencia NuGet passa por ele. Cobre a forma como o defeito aparece na
/// pratica — alguem colando um <c>HttpClient</c> num helper — e nao a forma
/// teorica. Dito isto, e estritamente melhor que a ausencia de verificacao.
/// </para>
/// <para>
/// <b>Se este teste ficar vermelho, nao "conserte" o teste.</b> Ele esta
/// apontando uma violacao do contrato §5; o caminho e remover a chamada ou
/// registrar em <c>DEPENDENCIAS.md</c> e levar a decisao ao usuario.
/// </para>
/// </remarks>
public sealed class ContractSemRedeTests
{
    /// <summary>
    /// Tokens que nao podem aparecer em <c>src/</c>. A lista e de <b>nomes de
    /// tipo</b>, nao de palavras: nao ha motivo para um arquivo do nucleo citar
    /// <c>HttpClient</c> ou <c>System.Net</c> em prosa.
    /// </summary>
    private static readonly string[] Proibidos =
    [
        "HttpClient",
        "System.Net",
        "WebRequest",
        "WebClient",
        "TcpClient",
        "UdpClient",
        "SmtpClient",
        "Dns.GetHost",
    ];

    [Fact]
    public void Src_NaoUsaApiDeRede()
    {
        var achados = new List<string>();

        foreach (var (caminho, numero, linha) in LinhasDeSrc())
        {
            var token = TokenProibido(linha);
            if (token is not null)
            {
                achados.Add($"{caminho}:{numero} [{token}] {linha.Trim()}");
            }
        }

        Assert.True(
            achados.Count == 0,
            "O contrato §5 proibe chamada de rede no nucleo. Achado(s):\n  " +
            string.Join("\n  ", achados));
    }

    /// <summary>
    /// Controle positivo <b>do mecanismo</b>: o casamento acha o que tem de achar.
    /// </summary>
    /// <remarks>
    /// <b>Por que este teste e obrigatorio e o de contagem nao basta.</b> A
    /// primeira versao desta guarda provava apenas que a varredura <i>leu</i>
    /// arquivos (contando-os). Isso nao prova nada sobre o casamento: um
    /// <c>Contains</c> invertido, um comparador de cultura errada ou uma lista
    /// <c>Proibidos</c> esvaziada por engano deixariam o teste principal
    /// <b>verde para sempre</b>, com a varredura lendo 209 arquivos. Aqui a
    /// entrada e sintetica e o resultado e conhecido.
    /// </remarks>
    [Theory]
    [InlineData("var cliente = new HttpClient();", "HttpClient")]
    [InlineData("using System.Net.Http;", "System.Net")]
    [InlineData("var r = WebRequest.Create(url);", "WebRequest")]
    [InlineData("var s = new TcpClient();", "TcpClient")]
    public void Mecanismo_AchaOTokenProibido(string linha, string esperado)
    {
        Assert.Equal(esperado, TokenProibido(linha));
    }

    [Theory]
    [InlineData("var total = notas.Sum();")]
    [InlineData("// a camada e invisivel: 3 Tr")]
    [InlineData("public sealed class CtcDecoder")]
    [InlineData("")]
    public void Mecanismo_NaoAcusaCodigoLimpo(string linha)
    {
        Assert.Null(TokenProibido(linha));
    }

    /// <summary>
    /// Guarda de vacuidade: prova que a varredura acima mediu alguma coisa.
    /// </summary>
    /// <remarks>
    /// Sem isto, um caminho de raiz errado (ou um <c>src/</c> renomeado) faria o
    /// teste principal passar com zero arquivos — verde sem ter medido nada, que
    /// e o pior resultado possivel. Os numeros sao medidos: <b>209 arquivos</b> e
    /// <b>12 projetos</b> em 2026-09-17. O piso fica abaixo disso para nao virar
    /// um segundo teste de contagem de arquivos.
    /// </remarks>
    [Fact]
    public void Src_FoiVarridoDeVerdade()
    {
        var linhas = LinhasDeSrc();

        var arquivos = linhas.Select(l => l.Caminho).Distinct().Count();
        var projetos = linhas
            .Select(l => l.Caminho.Split('/'))
            .Where(partes => partes.Length > 1)
            .Select(partes => partes[0])
            .Distinct()
            .Count();

        Assert.True(arquivos >= 150, $"apenas {arquivos} arquivos varridos em src/ (esperado ~209)");
        Assert.True(projetos >= 10, $"apenas {projetos} projetos varridos em src/ (esperado 12)");
    }

    /// <summary>Primeiro token proibido da linha, ou <c>null</c>.</summary>
    private static string? TokenProibido(string linha)
    {
        foreach (var token in Proibidos)
        {
            if (linha.Contains(token, StringComparison.Ordinal))
            {
                return token;
            }
        }

        return null;
    }

    /// <summary>
    /// Todas as linhas de <c>src/**/*.cs</c>, sem <c>bin/</c> e <c>obj/</c>.
    /// </summary>
    /// <remarks>
    /// Le como texto (<c>ReadAllLines</c>), nao como codigo: nao ha parser de C#
    /// aqui de proposito — o custo de um Roslyn nesta varredura nao se paga, e um
    /// comentario citando <c>HttpClient</c> e um achado legitimo (e o sinal de que
    /// alguem estava pensando em usar).
    /// </remarks>
    private static List<(string Caminho, int Numero, string Linha)> LinhasDeSrc()
    {
        var raiz = Path.Combine(LargePdfFactory.FindRepoRoot(), "src");
        var resultado = new List<(string, int, string)>();

        if (!Directory.Exists(raiz))
        {
            return resultado;
        }

        foreach (var arquivo in Directory.EnumerateFiles(raiz, "*.cs", SearchOption.AllDirectories))
        {
            var normalizado = arquivo.Replace('\\', '/');
            if (normalizado.Contains("/bin/", StringComparison.Ordinal) ||
                normalizado.Contains("/obj/", StringComparison.Ordinal))
            {
                continue;
            }

            var relativo = Path.GetRelativePath(raiz, arquivo).Replace('\\', '/');
            var linhas = File.ReadAllLines(arquivo);
            for (var i = 0; i < linhas.Length; i++)
            {
                resultado.Add((relativo, i + 1, linhas[i]));
            }
        }

        return resultado;
    }
}
