using System.Globalization;
using System.Text;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>O que fazer com uma imagem na gravacao.</summary>
public enum ImageEditKind
{
    /// <summary>Apagar o desenho (o <c>Do</c> sai do content stream).</summary>
    Delete,

    /// <summary>Trocar os bytes do XObject, mantendo posicao e tamanho.</summary>
    Replace,

    /// <summary>Gravar um bloco novo (XObject novo + content stream novo).</summary>
    Insert,

    /// <summary>Mover ou redimensionar, reescrevendo os operandos do <c>cm</c>.</summary>
    Transform,
}

/// <summary>
/// Plano de gravacao de uma imagem (S14b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que este plano vive dentro de <see cref="TextEditPlan"/>.</b> O
/// <c>IncrementalPatchWriter</c> recebe uma lista de planos e ja trata planos
/// compostos — <c>Reflow</c>, <c>Style</c> e <c>Insertion</c> sao sub-planos
/// opcionais do mesmo record. Acrescentar um parametro novo ao
/// <c>IPatchWriter.Apply</c> mudaria a assinatura usada pela S12b e pelos
/// testes; acrescentar um sub-plano segue o desenho que ja existe.
/// </para>
/// <para>
/// <b>O plano e recomputado do modelo no Save</b>, nunca guardado: o
/// <see cref="ImageObject.Range"/> e um byte range no content stream, e o
/// content stream e reescrito a cada gravacao — o mesmo motivo que a S11b
/// documentou para o texto.
/// </para>
/// </remarks>
public sealed record ImageEditPlan(
    ImageObject Image,
    ImageEditKind Kind,
    bool CanApply,
    string? Warning)
{
    public bool WrapOriginalDraw { get; init; }
    public bool IsolateOccurrence { get; init; }
    public ModelMatrix? LocalToPage { get; init; }
    /// <summary>Imagem nova (Replace e Insert).</summary>
    public ImageXObjectStream? Stream { get; init; }

    /// <summary>Range a substituir no content stream (Delete e Transform).</summary>
    public OperatorRange ReplaceRange { get; init; } = OperatorRange.Empty;

    /// <summary>
    /// Bytes que entram no lugar de <see cref="ReplaceRange"/>.
    /// </summary>
    /// <remarks>
    /// Apagar e <b>vazio de proposito</b>: o <c>q ... cm ... Q</c> que sobra e um
    /// no-op que restaura a CTM sozinho. Remover o <c>q</c>/<c>Q</c> junto
    /// desbalancearia a pilha e mudaria todo o resto da pagina.
    /// </remarks>
    public byte[] ReplacementOperator { get; init; } = [];

    public static ImageEditPlan Refuse(ImageObject image, ImageEditKind kind, string reason) =>
        new(image, kind, false, $"Nao foi possivel editar {image.Id}: {reason}");
}

/// <summary>
/// Decide o que a gravacao vai escrever para cada imagem (S14b).
/// </summary>
/// <remarks>
/// Ima do <c>TextEngine</c> para imagem: as regras de "o que da para gravar com
/// seguranca" vivem aqui, num lugar so, e a UI nao decide nada por conta propria.
/// Toda recusa sai com motivo legivel, porque "o botao nao faz nada" e o pior
/// resultado possivel.
/// </remarks>
public static class ImageEngine
{
    /// <summary>
    /// Apagar o desenho da imagem.
    /// </summary>
    /// <remarks>
    /// Recusa quando o <c>Do</c> esta dentro de um Form XObject: o stream do
    /// Form e compartilhado por todas as paginas que o invocam, e apagar ali
    /// apagaria a imagem em todas elas.
    /// </remarks>
    public static ImageEditPlan PlanDeletion(ImageObject image)
    {
        ArgumentNullException.ThrowIfNull(image);

        // Bloco novo (S14d): nao esta no arquivo, entao nao ha `Do` para tirar.
        // Apagar aqui e so deixar de gravar — e o `IsDeleted` que o
        // EditPlanBuilder respeita. Sem este ramo a recusa seria "a imagem nao
        // foi localizada no content stream", que descreve um defeito de analise
        // onde na verdade nao ha defeito nenhum.
        if (image.IsInserted)
        {
            return new ImageEditPlan(image, ImageEditKind.Delete, true, null)
            {
                ReplaceRange = OperatorRange.Empty,
                ReplacementOperator = [],
            };
        }

        if (!image.Range.IsValid)
        {
            return ImageEditPlan.Refuse(image, ImageEditKind.Delete, "a imagem nao foi localizada no content stream.");
        }

        if (image.InsideFormXObject)
        {
            return ImageEditPlan.Refuse(
                image,
                ImageEditKind.Delete,
                "a imagem esta dentro de um Form XObject, que e compartilhado por todas as paginas " +
                "que o usam — apagar aqui apagaria em todas.");
        }

        return new ImageEditPlan(image, ImageEditKind.Delete, true, null)
        {
            ReplaceRange = image.Range,
            ReplacementOperator = [],
        };
    }

    /// <summary>
    /// Trocar os bytes do XObject, mantendo posicao e tamanho.
    /// </summary>
    /// <param name="image">A imagem a trocar.</param>
    /// <param name="sharedReferenceCount">
    /// Quantas vezes o mesmo XObject e desenhado no documento. Maior que 1
    /// significa que a troca atinge outra pagina — e isso so acontece com
    /// <see cref="ImageReplacement.AllowShared"/>.
    /// </param>
    public static ImageEditPlan PlanReplacement(ImageObject image, int sharedReferenceCount = 1)
    {
        ArgumentNullException.ThrowIfNull(image);

        return image.Replacement is null
            ? ImageEditPlan.Refuse(image, ImageEditKind.Replace, "nao ha troca pedida para esta imagem.")
            : PlanReplacement(image, image.Replacement, sharedReferenceCount);
    }

    /// <summary>
    /// Troca de imagem validada a partir de um pedido explicito.
    /// </summary>
    /// <remarks>
    /// <b>Existe para o comando poder validar sem tocar no modelo.</b> O padrao
    /// da S11b e o construtor do comando consultar o motor e <b>so depois</b>
    /// mexer no documento; se o motor lesse o pedido de dentro do
    /// <see cref="ImageObject"/>, o comando teria de gravar o pedido no modelo,
    /// validar, e desfazer se falhasse — deixando o modelo sujo no meio do
    /// caminho se algo lancasse.
    /// </remarks>
    public static ImageEditPlan PlanReplacement(
        ImageObject image, ImageReplacement replacement, int sharedReferenceCount = 1)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(replacement);

        if (!image.CanReplaceInPlace)
        {
            var why = image.IsInline
                ? "a imagem e inline (BI/ID/EI): nao ha XObject para redefinir."
                : image.InsideFormXObject
                    ? "a imagem esta dentro de um Form XObject, compartilhado por varias paginas."
                    : "a imagem nao tem objeto indireto.";

            return ImageEditPlan.Refuse(image, ImageEditKind.Replace, why);
        }

        bool isolate = sharedReferenceCount > 1 && replacement.IsolateOccurrence && image.Range.IsValid && !image.InsideFormXObject;
        if (sharedReferenceCount > 1 && !replacement.AllowShared && !isolate)
        {
            return ImageEditPlan.Refuse(
                image,
                ImageEditKind.Replace,
                $"o mesmo XObject e desenhado {sharedReferenceCount} vezes no documento: " +
                "trocar aqui troca em todas. Confirme para prosseguir.");
        }

        var stream = replacement.SelectedImage ?? ImageStreamBuilder.Build(replacement.SourceFilePath);
        if (!stream.CanApply)
        {
            return ImageEditPlan.Refuse(image, ImageEditKind.Replace, stream.Warning ?? "imagem de origem invalida.");
        }

        if (replacement.PreserveAspectRatio)
        {
            var box = image.CurrentBounds;
            if (!box.IsEmpty)
            {
                var origem = (double)stream.Width / stream.Height;
                var destino = box.Width / box.Height;

                // A comparacao e relativa, nao absoluta: 1,33 contra 1,34 e a
                // mesma proporcao para qualquer efeito visual, enquanto 1,33
                // contra 1,00 e uma foto 4:3 espremida num quadrado.
                if (Math.Abs(origem - destino) / destino > AspectTolerance)
                {
                    var origemText = origem.ToString("0.###", CultureInfo.InvariantCulture);
                    var destinoText = destino.ToString("0.###", CultureInfo.InvariantCulture);
                    var caixaText = string.Create(
                        CultureInfo.InvariantCulture, $"{box.Width:0.#} x {box.Height:0.#} pt");

                    return ImageEditPlan.Refuse(
                        image,
                        ImageEditKind.Replace,
                        $"a imagem nova tem proporcao {origemText}:1 e o espaco que ela vai ocupar " +
                        $"({caixaText}) tem {destinoText}:1 — trocar aqui distorceria a imagem. " +
                        "Recorte o arquivo para a proporcao da caixa, ou desmarque " +
                        "'preservar proporcao' para esticar de proposito.");
                }
            }
        }

        return new ImageEditPlan(image, ImageEditKind.Replace, true, null) { Stream = stream, IsolateOccurrence = isolate };
    }

    /// <summary>
    /// Diferenca relativa de proporcao tolerada quando o usuario pediu para
    /// preservar a proporcao.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Um por cento</b> cobre o arredondamento de quem exporta a imagem
    /// ("200x150" contra "400x301") e ainda denuncia o caso que importa: a foto
    /// 4:3 entrando numa caixa quadrada, que e 33% de diferenca.
    /// </para>
    /// <para>
    /// <b>Por que recusar em vez de reamostrar.</b> Preservar a proporcao dentro
    /// de uma caixa de proporcao diferente exigiria <i>mexer nos pixels</i> —
    /// preencher a sobra com margem, ou recortar. O contrato proibe as duas
    /// coisas ("nao editar pixels da imagem: recorte, filtro, redesenho"), e
    /// mudar o <c>cm</c> para encaixar a imagem mudaria a posicao que o usuario
    /// pediu para manter. Entao o pedido explicito de preservar proporcao e
    /// honrado <b>recusando o que o violaria</b>, com o motivo e a saida na
    /// mensagem — em vez de aplicar em silencio uma distorcao que o usuario
    /// marcou uma caixa para evitar.
    /// </para>
    /// </remarks>
    public const double AspectTolerance = 0.01;

    /// <summary>
    /// Gravar um bloco de imagem novo, na caixa que o usuario desenhou.
    /// </summary>
    public static ImageEditPlan PlanInsertion(ImageObject image)
    {
        ArgumentNullException.ThrowIfNull(image);

        // O stream so e construido quando ha arquivo: Build lanca em caminho
        // vazio, e "sem arquivo" e uma recusa, nao um erro de programacao.
        var stream = string.IsNullOrWhiteSpace(image.SourceFilePath)
            ? ImageXObjectStream.Refuse("o bloco novo nao tem arquivo de imagem.")
            : image.SelectedImage ?? ImageStreamBuilder.Build(image.SourceFilePath);

        return PlanInsertion(image, stream);
    }

    /// <summary>
    /// Insercao validada a partir de um stream <b>ja construido</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Existe para o comando nao decodificar a imagem duas vezes.</b> As
    /// dimensoes de amostra de um bloco novo so sao conhecidas depois de
    /// decodificar o arquivo, e o objeto do modelo precisa delas <b>desde a
    /// construcao</b> (sao campos <c>init</c>-only, e
    /// <see cref="ImageObject.EffectiveDpi"/> depende delas). Sem esta
    /// sobrecarga, o comando construiria o stream para saber as dimensoes e o
    /// motor o construiria de novo para validar — decodificar um PNG de
    /// 4000x3000 duas vezes por clique.
    /// </para>
    /// <para>
    /// <b>O veredito continua sendo do motor.</b> A sobrecarga nao aceita o
    /// stream como prova de que a imagem serve: ela so evita o retrabalho. As
    /// mesmas recusas (bloco que nao e novo, sem arquivo, caixa sem area)
    /// continuam valendo aqui.
    /// </para>
    /// </remarks>
    public static ImageEditPlan PlanInsertion(ImageObject image, ImageXObjectStream stream)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(stream);

        if (!image.IsInserted)
        {
            return ImageEditPlan.Refuse(image, ImageEditKind.Insert, "a imagem nao e um bloco novo.");
        }

        if (string.IsNullOrWhiteSpace(image.SourceFilePath))
        {
            return ImageEditPlan.Refuse(image, ImageEditKind.Insert, "o bloco novo nao tem arquivo de imagem.");
        }

        var box = image.CurrentBounds;
        if (box.IsEmpty)
        {
            return ImageEditPlan.Refuse(image, ImageEditKind.Insert, "a caixa do bloco novo nao tem area.");
        }

        if (!stream.CanApply)
        {
            return ImageEditPlan.Refuse(image, ImageEditKind.Insert, stream.Warning ?? "imagem de origem invalida.");
        }

        return new ImageEditPlan(image, ImageEditKind.Insert, true, null) { Stream = stream };
    }

    /// <summary>
    /// DPI abaixo do qual a imagem aparece visivelmente borrada no espaco que
    /// ocupa.
    /// </summary>
    /// <remarks>
    /// 150 dpi e o piso usual de impressao; abaixo disso a falta de amostras
    /// aparece a olho nu. <b>Nao e uma recusa</b>: a imagem pode ser um
    /// placeholder de proposito, e recusar seria decidir pelo usuario. O aviso
    /// existe porque o sintoma ("ficou borrado depois de salvar") nao aponta
    /// sozinho para a resolucao.
    /// </remarks>
    public const double MinRecommendedDpi = 150;

    /// <summary>
    /// Aviso de resolucao baixa, ou <c>null</c> quando a imagem tem amostras de
    /// sobra para o espaco que ocupa.
    /// </summary>
    public static string? LowResolutionWarning(ImageObject image)
    {
        ArgumentNullException.ThrowIfNull(image);

        return LowResolutionWarning(image.WidthInSamples, image.HeightInSamples, image.CurrentBounds);
    }

    /// <summary>
    /// Aviso de resolucao baixa a partir de <b>dimensoes medidas</b>, para quem
    /// ainda nao tem um <see cref="ImageObject"/> com essas amostras.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Existe por causa da troca de imagem.</b> Ao trocar, as amostras que vao
    /// ocupar a caixa sao as do <b>arquivo novo</b> — o <see cref="ImageObject"/>
    /// ainda carrega as dimensoes da imagem antiga ate o Save. Calcular o aviso
    /// pelo objeto daria o dpi da imagem que esta saindo, que e exatamente a
    /// informacao errada: o aviso existe para dizer "a imagem que vai entrar
    /// ficara borrada".
    /// </para>
    /// <para>
    /// <b>O calculo e o mesmo, num lugar so.</b> A formula e a de
    /// <see cref="ImageObject.EffectiveDpi"/> — o menor dos dois eixos, porque
    /// uma imagem esticada num eixo so nao tem aquela resolucao. Duplicar a
    /// conta aqui criaria duas definicoes de "dpi efetivo" que divergiriam.
    /// </para>
    /// </remarks>
    /// <param name="widthInSamples">Largura da imagem que vai ocupar a caixa.</param>
    /// <param name="heightInSamples">Altura da imagem que vai ocupar a caixa.</param>
    /// <param name="box">Espaco que a imagem vai ocupar, em pontos.</param>
    public static string? LowResolutionWarning(int widthInSamples, int heightInSamples, ModelBounds box)
    {
        if (box.IsEmpty || widthInSamples <= 0 || heightInSamples <= 0)
        {
            return null;
        }

        // 1 polegada = 72 pt.
        var dpi = Math.Min(
            widthInSamples * 72.0 / box.Width,
            heightInSamples * 72.0 / box.Height);

        if (dpi >= MinRecommendedDpi)
        {
            return null;
        }

        // Os numeros sao formatados com cultura invariante ANTES de entrar na
        // mensagem: em pt-BR o separador decimal e a virgula, e uma mensagem com
        // "0,4 dpi" e lida como duas coisas.
        var dpiText = dpi.ToString("0.#", CultureInfo.InvariantCulture);
        var boxText = string.Create(
            CultureInfo.InvariantCulture, $"{box.Width:0.#} x {box.Height:0.#} pt");

        return $"A imagem tem {dpiText} dpi no espaco que vai ocupar ({boxText}): " +
            "ela vai aparecer borrada. Reduza a caixa ou use um arquivo com mais pixels.";
    }

    /// <summary>
    /// Mover ou redimensionar, reescrevendo os operandos do <c>cm</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A conta, e por que ela nao e <c>destino x inverso(CTM)</c>.</b> Em PDF o
    /// operador <c>cm</c> <i>concatena na propria CTM</i>: depois de
    /// <c>100 0 0 50 20 30 cm</c>, a CTM <b>e</b> <c>100 0 0 50 20 30</c>. Entao a
    /// CTM capturada no <c>Do</c> ja contem o <c>cm</c> que se quer reescrever, e
    /// dividir por ela uma vez deixaria a matriz "pela metade" — a imagem sairia
    /// num retangulo de 1 ponto, no canto da pagina, sem erro de sintaxe.
    /// </para>
    /// <para>
    /// A conta certa parte do que se quer: a CTM no <c>Do</c> tem de virar
    /// <c>destino</c>. Com <c>CTM = cm x CTM_externa</c>, o novo <c>cm</c> e
    /// </para>
    /// <code>
    /// novo_cm = destino x inverso(CTM_externa)
    ///         = destino x inverso(inverso(cm) x CTM)
    ///         = destino x inverso(CTM) x cm
    /// </code>
    /// <para>
    /// ou seja <b>três</b> multiplicacoes, e nao duas. O <c>cm</c> entra como
    /// fator da direita porque e ele que separa a CTM externa da CTM efetiva.
    /// </para>
    /// <para>
    /// Recusa quando nao ha <c>cm</c> proprio (a imagem escala pela CTM) ou
    /// quando ele esta fora de um <c>q</c>: nesse caso reescrever o operador
    /// mudaria tambem o que vem depois dele na pagina.
    /// </para>
    /// </remarks>
    public static ImageEditPlan PlanTransform(ImageObject image)
    {
        ArgumentNullException.ThrowIfNull(image);

        return !image.IsMovedOrResized
            ? ImageEditPlan.Refuse(image, ImageEditKind.Transform, "a imagem nao foi movida nem redimensionada.")
            : PlanTransform(image, image.CurrentBounds);
    }

    /// <summary>
    /// Mover/redimensionar validado a partir de uma caixa explicita.
    /// </summary>
    /// <remarks>Mesma razao da sobrecarga de <see cref="PlanReplacement"/>: o
    /// comando valida antes de gravar a caixa no modelo.</remarks>
    public static ImageEditPlan PlanTransform(ImageObject image, ModelBounds newBounds)
    {
        ArgumentNullException.ThrowIfNull(image);

        // Bloco novo (S14d): a caixa vive no modelo, nao ha `cm` no arquivo para
        // reescrever. O plano existe para o portao do comando passar e para o
        // aviso de dpi sair — quem grava a posicao e `PlanInsertion`, que le
        // `CurrentBounds` e monta o content stream novo.
        //
        // Sem este ramo a recusa seria "a imagem e desenhada no quadrado unitario,
        // sem cm proprio — a posicao vem da CTM": verdade para uma imagem DO
        // ARQUIVO, mentira para um bloco que ainda nao foi gravado.
        if (image.IsInserted)
        {
            return newBounds.IsEmpty
                ? ImageEditPlan.Refuse(image, ImageEditKind.Transform, "a caixa nova nao tem area.")
                : new ImageEditPlan(image, ImageEditKind.Transform, true, null)
                {
                    ReplaceRange = OperatorRange.Empty,
                    ReplacementOperator = [],
                };
        }

        if (!image.CanTransform)
        {
            var why = image.IsInline
                ? "a imagem e inline: nao tem cm proprio para reescrever."
                : !image.MatrixRange.IsValid
                    ? "a imagem e desenhada no quadrado unitario, sem cm proprio — a posicao vem da CTM."
                    : "o cm da imagem esta fora de um q/Q e vaza para o resto da pagina.";

            return ImageEditPlan.Refuse(image, ImageEditKind.Transform, why);
        }

        if (newBounds.IsEmpty)
        {
            return ImageEditPlan.Refuse(image, ImageEditKind.Transform, "a caixa nova nao tem area.");
        }

        if (!image.Ctm.TryInvert(out var inverseCtm))
        {
            return ImageEditPlan.Refuse(image, ImageEditKind.Transform, "a CTM da pagina e degenerada.");
        }

        if (image.HasLocalizedDraw && image.DisplayToPage is { } displayToPage && !image.BoundingBox.IsEmpty)
        {
            var local = image.DisplayTransform(newBounds).Multiply(displayToPage).Multiply(inverseCtm);
            static byte[] MatrixBytes(ModelMatrix m) => Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
                $"{m.A:0.##########} {m.B:0.##########} {m.C:0.##########} {m.D:0.##########} {m.E:0.##########} {m.F:0.##########} cm"));
            if (image.IsolatedDrawMatrix)
                return new(image, ImageEditKind.Transform, true, null) { ReplaceRange = image.MatrixRange,
                    ReplacementOperator = MatrixBytes(local.Multiply(image.DrawMatrix)) };
            return new(image, ImageEditKind.Transform, true, null) { ReplaceRange = image.Range,
                WrapOriginalDraw = true, ReplacementOperator = MatrixBytes(local) };
        }

        // Tres fatores, na ordem do comentario do metodo: destino x inverso(CTM)
        // x cm. Tirar o ultimo fator nao "quase funciona": funciona em toda
        // pagina cuja CTM externa seja a identidade e erra em todas as outras.
        var target = ModelMatrix.FromBounds(newBounds);
        var cm = target.Multiply(inverseCtm).Multiply(image.DrawMatrix);

        var operand = string.Create(
            CultureInfo.InvariantCulture,
            $"{Num(cm.A)} {Num(cm.B)} {Num(cm.C)} {Num(cm.D)} {Num(cm.E)} {Num(cm.F)} cm");

        return new ImageEditPlan(image, ImageEditKind.Transform, true, null)
        {
            ReplaceRange = image.MatrixRange,
            ReplacementOperator = Encoding.ASCII.GetBytes(operand),
        };
    }

    /// <summary>
    /// Numero de linhas do PDF: sem notacao cientifica e sem virgula decimal.
    /// </summary>
    /// <remarks>
    /// Cultura invariante e obrigatoria: em pt-BR <c>0,5</c> nao e um numero em
    /// PDF. Foi exatamente o defeito que deixou os retangulos do <c>hard-12</c>
    /// pretos (ver <c>PENDENCIAS.md</c>).
    /// </remarks>
    private static string Num(double value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);
}
