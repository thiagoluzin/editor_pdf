using System.Globalization;
using PDFStudio.DocumentModel;

namespace PDFStudio.ScannedEdit;

/// <summary>
/// Em que resolucao renderizar a pagina para o OCR cair na grade da imagem (S20b).
/// </summary>
/// <param name="Ok">Falso quando nao ha imagem que sirva, ou quando a grade nao fecha.</param>
/// <param name="Imagem">A imagem escolhida (a maior que possa ser redefinida).</param>
/// <param name="Escala">Fator do render: pixels por ponto (1,0 = 72 dpi).</param>
/// <param name="LarguraEsperada">Largura do bitmap que o render vai produzir.</param>
/// <param name="AlturaEsperada">Altura do bitmap que o render vai produzir.</param>
/// <param name="Motivo">Sempre preenchido, com os numeros das duas pontas.</param>
/// <remarks>
/// <b>Este e o elo que faltava na Fase 5.</b> O
/// <see cref="ScannedEditPlanner"/> so aceita a pagina quando o bitmap do OCR
/// tem as <b>mesmas dimensoes</b> da imagem do arquivo (tolerancia de 1 px) —
/// mas o bitmap nasce de um render, e nada no sistema dizia em que escala
/// renderizar. Os testes da S20 nunca sentiram falta: eles <b>desenham</b> o
/// scan (<c>S20Support.Desenhar</c>) e nunca renderizam um PDF de verdade.
/// </remarks>
public sealed record OcrRasterPlan(
    bool Ok,
    ImageObject? Imagem,
    double Escala,
    int LarguraEsperada,
    int AlturaEsperada,
    string Motivo)
{
    /// <summary>
    /// Fator de escala que faz a largura da pagina virar a largura em amostras.
    /// </summary>
    public static double EscalaPara(int amostras, double larguraPt)
    {
        if (amostras <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(amostras), amostras, "a imagem tem de ter amostras.");
        }

        if (larguraPt <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(larguraPt), larguraPt, "a pagina tem de ter largura em pontos.");
        }

        return amostras / larguraPt;
    }

    /// <summary>
    /// Verdadeiro quando o bitmap esperado bate com a grade da imagem dentro da
    /// tolerancia do planejador.
    /// </summary>
    public bool BateComAGrade => Imagem is not null
        && Math.Abs(LarguraEsperada - Imagem.WidthInSamples) <= ScannedEditPlanner.TolerancePx
        && Math.Abs(AlturaEsperada - Imagem.HeightInSamples) <= ScannedEditPlanner.TolerancePx;

    /// <summary>
    /// Escolhe a imagem e a escala para o OCR da pagina.
    /// </summary>
    /// <remarks>
    /// <b>Por que recusar quando a grade nao fecha.</b> Renderizar um scan de
    /// 300 dpi custa segundos e dezenas de MB; descobrir no fim que o
    /// planejador vai recusar por 8 px de diferenca e o pior desenho possivel.
    /// A recusa vem <b>antes</b> do gasto, com as duas grades na mensagem — o
    /// mesmo cuidado do <see cref="ScannedEditPlanner"/>, que lista as dimensoes
    /// das duas pontas em vez de dizer "a resolucao nao bate".
    /// </remarks>
    public static OcrRasterPlan Escolher(PageModel pagina, IReadOnlyList<ImageObject> imagens)
    {
        ArgumentNullException.ThrowIfNull(pagina);
        ArgumentNullException.ThrowIfNull(imagens);

        if (pagina.WidthPt <= 0 || pagina.HeightPt <= 0)
        {
            return new OcrRasterPlan(
                false,
                null,
                0,
                0,
                0,
                $"a pagina {pagina.PageIndex} nao tem dimensao em pontos " +
                $"({Num(pagina.WidthPt)}x{Num(pagina.HeightPt)} pt).");
        }

        var aproveitaveis = imagens
            .Where(i => i.WidthInSamples > 0 && i.HeightInSamples > 0 && i.CanReplaceInPlace)
            .ToList();

        if (aproveitaveis.Count == 0)
        {
            var porque = imagens.Count == 0
                ? "a pagina nao tem imagem nenhuma."
                : $"a pagina tem {imagens.Count} imagem(ns) e nenhuma pode ser redefinida no " +
                  "arquivo (inline, dentro de Form XObject ou sem objeto indireto).";

            return new OcrRasterPlan(
                false, null, 0, 0, 0,
                "nao ha como rodar o OCR na resolucao da imagem: " + porque);
        }

        // A MAIOR imagem da pagina e o scan. Num scan de pagina inteira o logo e
        // o carimbo tambem estao la dentro, mas sao menores — e a correlacao do
        // planejador e por dimensao, nao por posicao.
        var imagem = aproveitaveis.MaxBy(i => (long)i.WidthInSamples * i.HeightInSamples)!;
        var escala = EscalaPara(imagem.WidthInSamples, pagina.WidthPt);
        var largura = (int)Math.Round(pagina.WidthPt * escala);
        var altura = (int)Math.Round(pagina.HeightPt * escala);

        var plano = new OcrRasterPlan(
            true,
            imagem,
            escala,
            largura,
            altura,
            $"renderizar a {Num(escala * 72)} dpi: a pagina de " +
            $"{Num(pagina.WidthPt)}x{Num(pagina.HeightPt)} pt vira {largura}x{altura} px, " +
            $"contra a grade de {imagem.WidthInSamples}x{imagem.HeightInSamples} da imagem.");

        if (plano.BateComAGrade)
        {
            return plano;
        }

        return plano with
        {
            Ok = false,
            Motivo =
                $"a pagina ({Num(pagina.WidthPt)}x{Num(pagina.HeightPt)} pt) e a imagem " +
                $"({imagem.WidthInSamples}x{imagem.HeightInSamples} px) nao tem a mesma " +
                $"proporcao: renderizar na largura da imagem daria {largura}x{altura} px, " +
                $"e o planejador recusa acima de {ScannedEditPlanner.TolerancePx} px de " +
                "diferenca. Sem grade comum, a caixa do OCR erra o alvo e sobra fantasma " +
                "do texto antigo.",
        };
    }

    /// <summary>Numero com cultura invariante: em pt-BR o decimal e virgula.</summary>
    private static string Num(double valor) =>
        valor.ToString("0.##", CultureInfo.InvariantCulture);
}
