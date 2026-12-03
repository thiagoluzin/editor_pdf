namespace PDFStudio.DocumentModel;

/// <summary>
/// Uma imagem de uma pagina — XObject <c>/Subtype /Image</c> ou imagem inline
/// (<c>BI ... ID ... EI</c>).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="BoundingBox"/> esta no espaco exibido da pagina (mesma convencao
/// de <see cref="TextObject"/>), ou seja, ja com <c>CTM</c> e <c>/Rotate</c>
/// aplicados.
/// </para>
/// <para>
/// <b>S14b — a imagem virou objeto editavel.</b> Alem de descrever a imagem
/// (dimensoes, cor, filtro), este objeto agora sabe <b>onde ela e desenhada</b>
/// (<see cref="Range"/>, <see cref="MatrixRange"/>, <see cref="Ctm"/>) e
/// <b>qual objeto redefinir</b> (<see cref="XObjectObjectNumber"/>). Sem isso,
/// apagar/mover/substituir seria adivinhacao.
/// </para>
/// </remarks>
public sealed class ImageObject
{
    public required string Id { get; init; }

    public required int PageIndex { get; init; }

    /// <summary>
    /// Posicao desta imagem na lista de imagens que o leitor entrega para a
    /// pagina (o indice em <c>Page.GetImages()</c>).
    /// </summary>
    /// <remarks>
    /// <b>E a chave de correlacao com o leitor</b>, e existe em vez de se
    /// extrair o numero do <see cref="Id"/>: a extracao (S14b) precisa voltar ao
    /// objeto do leitor para pegar os bytes, e fazer isso por <c>string</c>
    /// quebraria no dia em que o formato do Id mudasse. Quem consome <b>confere</b>
    /// as dimensoes antes de usar — a ordem da lista e do leitor, nao nossa.
    /// </remarks>
    public int ImageIndex { get; init; }

    /// <summary>Caixa da imagem na pagina, em pontos PDF, como esta no arquivo.</summary>
    public ModelBounds BoundingBox { get; init; }

    /// <summary>Nome do recurso (<c>Im1</c>) quando veio de <c>Do</c>; nulo para imagem inline.</summary>
    public string? ResourceName { get; init; }

    /// <summary>Verdadeiro quando a imagem veio de <c>BI/ID/EI</c>.</summary>
    public bool IsInline { get; init; }

    /// <summary>Largura em amostras (pixels da imagem original).</summary>
    public int WidthInSamples { get; init; }

    /// <summary>Altura em amostras.</summary>
    public int HeightInSamples { get; init; }

    /// <summary>Bits por componente.</summary>
    public int BitsPerComponent { get; init; }

    /// <summary>Verdadeiro quando a imagem e uma mascara (<c>/ImageMask true</c>).</summary>
    public bool IsImageMask { get; init; }
    public bool HasTransparencyMask { get; init; }

    /// <summary>Filtros declarados (<c>FlateDecode</c>, <c>DCTDecode</c>, ...), na ordem do PDF.</summary>
    public IReadOnlyList<string> Filters { get; init; } = [];

    /// <summary>Espaco de cor declarado, quando legivel (<c>DeviceRGB</c>, <c>ICCBased</c>, ...).</summary>
    public string? ColorSpace { get; init; }

    /// <summary>Content stream que desenhou a imagem.</summary>
    public string SourceStreamId { get; init; } = string.Empty;

    // -------------------------------------------------------------------
    //  S14b — onde a imagem e desenhada
    // -------------------------------------------------------------------

    /// <summary>
    /// Range do desenho no content stream decodificado: o <c>Do</c>, ou o bloco
    /// <c>BI ... EI</c> inteiro quando inline.
    /// </summary>
    public OperatorRange Range { get; init; } = OperatorRange.Empty;

    /// <summary>Range do <c>cm</c> que posiciona esta imagem (vazio quando nao ha).</summary>
    public OperatorRange MatrixRange { get; init; } = OperatorRange.Empty;

    /// <summary>Matriz declarada pelo <c>cm</c> que precede esta imagem (identidade quando nao ha).</summary>
    /// <remarks>
    /// <b>E o <i>ultimo</i> <c>cm</c> antes do <c>Do</c>, nao a CTM.</b> Em PDF o
    /// operador <c>cm</c> concatena na propria CTM, entao esta matriz ja esta
    /// <i>dentro</i> de <see cref="Ctm"/>: a relacao e
    /// <c>Ctm = DrawMatrix x CTM_externa</c>. Reescrever o <c>cm</c> para mover a
    /// imagem exige os <b>tres</b> fatores
    /// (<c>destino x inverso(Ctm) x DrawMatrix</c>) — ver
    /// <c>ImageEngine.PlanTransform</c>.
    /// </remarks>
    public ModelMatrix DrawMatrix { get; init; } = ModelMatrix.Identity;

    /// <summary>
    /// CTM <b>em vigor no momento do desenho</b> — ja com o <c>cm</c> desta
    /// imagem concatenado, e com todo <c>cm</c> externo e <c>/Rotate</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>E a matriz efetiva da imagem:</b> o desenho no quadrado unitario
    /// transformado por ela da a caixa impressa. Nao multiplicar por
    /// <see cref="DrawMatrix"/> de novo — ele ja esta aqui.
    /// </para>
    /// <para>
    /// Mover em coordenadas de pagina exige
    /// <c>novo_cm = desejado x inverso(Ctm) x DrawMatrix</c>: os dois primeiros
    /// fatores trazem a CTM externa e o terceiro devolve o <c>cm</c> que sera
    /// reescrito. Usar so <c>desejado x inverso(Ctm)</c> acerta por acidente em
    /// pagina de CTM identidade e erra em todas as outras.
    /// </para>
    /// </remarks>
    public ModelMatrix Ctm { get; init; } = ModelMatrix.Identity;
    public (double Horizontal, double Vertical)? EffectiveResolution
    {
        get
        {
            double width = double.Hypot(Ctm.A, Ctm.B), height = double.Hypot(Ctm.C, Ctm.D);
            return SourceStreamId.Length > 0 && width > 0 && height > 0 && WidthInSamples > 0 && HeightInSamples > 0
                ? (WidthInSamples * 72 / width, HeightInSamples * 72 / height) : null;
        }
    }
    public ModelMatrix? DisplayToPage { get; init; }
    public bool IsolatedDrawMatrix { get; init; }
    public IReadOnlyList<FormInvocation> FormPath { get; init; } = [];
    public bool HasLocalizedDraw => DisplayToPage.HasValue && Range.IsValid &&
        (!InsideFormXObject || FormPath.Count > 0);
    public ModelMatrix DisplayTransform(ModelBounds target)
    {
        var frame = DisplayToPage ?? ModelMatrix.Identity;
        if (!frame.TryInvert(out var pageToDisplay) || BoundingBox.IsEmpty || IsInserted)
            return ModelMatrix.FromBounds(target);
        var original = Ctm.Multiply(pageToDisplay);
        if (target == BoundingBox) return original;
        var sx = target.Width / BoundingBox.Width;
        var sy = target.Height / BoundingBox.Height;
        return original.Multiply(new ModelMatrix(sx, 0, 0, sy,
            target.Left - BoundingBox.Left * sx, target.Bottom - BoundingBox.Bottom * sy));
    }

    /// <summary>Profundidade de <c>q</c>/<c>Q</c> no momento do desenho.</summary>
    /// <remarks>Zero significa que o <c>cm</c> vaza para o resto da pagina.</remarks>
    public int GraphicsStateDepth { get; init; }

    /// <summary>Numero do objeto indireto do XObject (0 para inline ou XObject direto).</summary>
    public long XObjectObjectNumber { get; init; }

    /// <summary>Verdadeiro quando o <c>Do</c> esta dentro de um Form XObject (stream compartilhado).</summary>
    public bool InsideFormXObject { get; init; }

    // -------------------------------------------------------------------
    //  S14b — estado de edicao
    // -------------------------------------------------------------------

    private ModelBounds? _currentBounds;

    /// <summary>
    /// Caixa atual da imagem na pagina (arrastar/redimensionar na overlay).
    /// Vale <see cref="BoundingBox"/> enquanto o usuario nao mexer.
    /// </summary>
    public ModelBounds CurrentBounds
    {
        get => _currentBounds ?? BoundingBox;
        set => _currentBounds = value;
    }

    /// <summary>Verdadeiro quando a imagem foi movida ou redimensionada.</summary>
    public bool IsMovedOrResized => _currentBounds is { } b && b != BoundingBox;

    /// <summary>
    /// Bloco novo, criado pelo usuario: ainda nao existe no arquivo.
    /// </summary>
    /// <remarks>
    /// Mesma distincao de <see cref="TextObject.IsInserted"/>: um bloco
    /// inserido so passa a existir depois de Salvar, quando o documento e
    /// reaberto e a analise o encontra como imagem comum. Misturar os dois faria
    /// a cobertura de imagem (S08) contar como "imagem do PDF" algo que ainda
    /// nao foi gravado.
    /// </remarks>
    public bool IsInserted { get; init; }

    /// <summary>Arquivo de origem da imagem a gravar (bloco novo ou troca).</summary>
    public string? SourceFilePath { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public PDFStudio.Core.Editing.ImageXObjectStream? SelectedImage { get; init; }

    /// <summary>
    /// Pedido de troca desta imagem: o XObject sera redefinido com os bytes de
    /// <see cref="ImageReplacement.SourceFilePath"/>.
    /// </summary>
    /// <remarks>
    /// <b>Substituir e uma operacao global.</b> O XObject pode estar desenhado em
    /// mais de uma pagina; redefini-lo troca a imagem em todas. Por isso o
    /// pedido carrega <see cref="ImageReplacement.AllowShared"/> — sem ele, a
    /// gravacao recusa em vez de mudar pagina que o usuario nao esta vendo.
    /// </remarks>
    public ImageReplacement? Replacement { get; set; }

    /// <summary>Verdadeiro quando a imagem foi marcada para remocao.</summary>
    public bool IsDeleted { get; set; }

    /// <summary>Verdadeiro quando ha qualquer alteracao pendente nesta imagem.</summary>
    public bool IsModified => IsDeleted || IsMovedOrResized || Replacement is not null;

    /// <summary>
    /// DPI efetivo: quantos pixels da imagem por polegada do espaco que ela
    /// ocupa na pagina.
    /// </summary>
    /// <remarks>
    /// <b>Nao existe no arquivo.</b> E a razao entre as amostras e o tamanho
    /// impresso, e e o que permite avisar "esta imagem vai ficar borrada" antes
    /// de aplicar (a mesma conta serve para denunciar um scan que perdeu
    /// resolucao na conversao).
    /// </remarks>
    public double EffectiveDpi
    {
        get
        {
            var bounds = CurrentBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return 0;
            }

            // 1 polegada = 72 pt. Usa o menor dos dois eixos: se a imagem foi
            // esticada num eixo so, o eixo esticado nao e a resolucao real.
            var dpiX = (Replacement?.SelectedImage?.Width ?? WidthInSamples) * 72.0 / bounds.Width;
            var dpiY = (Replacement?.SelectedImage?.Height ?? HeightInSamples) * 72.0 / bounds.Height;
            return Math.Min(dpiX, dpiY);
        }
    }

    /// <summary>
    /// A imagem pode ser substituida/trocada no lugar (redefinindo o XObject).
    /// </summary>
    /// <remarks>
    /// Exige objeto indireto: imagem inline nao tem objeto, e imagem dentro de
    /// Form XObject tem um stream compartilhado por todas as paginas que o
    /// invocam.
    /// </remarks>
    public bool CanReplaceInPlace => !IsInline && XObjectObjectNumber > 0 && !InsideFormXObject;

    /// <summary>
    /// A imagem pode ser movida/redimensionada reescrevendo o <c>cm</c> dela.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Exige <c>cm</c> proprio (imagem desenhada no quadrado unitario escala
    /// pela CTM) e que ele esteja <b>dentro</b> de um <c>q</c> — um <c>cm</c>
    /// solto vaza para o que vem depois na pagina.
    /// </para>
    /// <para>
    /// <b>Bloco novo (S14d) aceita, e por um motivo diferente.</b> Ele nao tem
    /// <c>cm</c> nenhum <i>no arquivo</i> — nao ha operador para reescrever. A
    /// caixa dele vive <b>so no modelo</b> (<see cref="CurrentBounds"/>), e e ela
    /// que a gravacao le para montar o content stream novo
    /// (<c>ImageEngine.PlanInsertion</c>). Sem esta linha, mover um bloco recem
    /// inserido era recusado com o motivo <i>"a posicao vem da CTM"</i>, que para
    /// quem nao esta no arquivo e simplesmente falso: a posicao vem do modelo.
    /// </para>
    /// </remarks>
    public bool CanTransform =>
        IsInserted || HasLocalizedDraw || (!IsInline && MatrixRange.IsValid && GraphicsStateDepth > 0);

    /// <summary>
    /// Copia rasa, suficiente para memento e snapshot.
    /// </summary>
    /// <remarks>
    /// Sem o clone, uma mudanca em <see cref="CurrentBounds"/> ou
    /// <see cref="Replacement"/> no objeto "vivo" vaza para o snapshot e o
    /// Undo passa a restaurar o estado errado — o mesmo cuidado que a S10
    /// documentou para <see cref="TextObject.Clone"/>.
    /// </remarks>
    public ImageObject Clone() => (ImageObject)MemberwiseClone();

    public override string ToString() =>
        $"{Id} {WidthInSamples}x{HeightInSamples} bpc={BitsPerComponent}" +
        $"{(IsInline ? " inline" : string.Empty)}{(IsImageMask ? " mask" : string.Empty)}" +
        $"{(IsInserted ? " novo" : string.Empty)} {CurrentBounds}";
}

/// <summary>
/// Pedido de troca de imagem (S14b): quais bytes passam a valer no lugar dos
/// atuais, e se a troca pode atingir outras paginas.
/// </summary>
/// <param name="SourceFilePath">Arquivo da imagem nova (JPEG, PNG, ...).</param>
/// <param name="PreserveAspectRatio">
/// <para>
/// Verdadeiro para <b>recusar</b> a troca quando a imagem nova tem proporcao
/// diferente da caixa que vai ocupar — o pedido explicito de "nao distorcer".
/// </para>
/// <para>
/// <b>O padrao e falso, e o padrao descreve o que a operacao faz.</b> Trocar a
/// imagem redefinine o XObject e nao toca no <c>cm</c>: a caixa continua a mesma
/// e a imagem nova a preenche, esticando se a proporcao for outra. Esse <i>e</i>
/// o comportamento padrao, entao a bandeira e um pedido a mais, nao um pedido de
/// volta. Um padrao "recusar" para um comportamento que nao e o padrao faria o
/// caso comum ("troquei o logo por outro") falhar sem o usuario ter pedido nada.
/// </para>
/// <para>
/// <b>Por que preservar proporcao recusa em vez de reamostrar.</b> Encaixar uma
/// imagem de proporcao diferente numa caixa fixa exigiria <i>mexer nos pixels</i>
/// (preencher a sobra com margem, ou recortar), e o contrato proibe as duas
/// coisas ("nao editar pixels da imagem: recorte, filtro, redesenho"). Mudar o
/// <c>cm</c> mudaria a posicao que o usuario pediu para manter. Entao o pedido e
/// honrado recusando o que o violaria, com o motivo e a saida na mensagem.
/// </para>
/// </param>
/// <param name="AllowShared">
/// Verdadeiro quando o usuario confirmou que a troca pode atingir todas as
/// paginas que desenham o mesmo XObject.
/// </param>
public sealed record ImageReplacement(
    string SourceFilePath,
    bool PreserveAspectRatio = false,
    bool AllowShared = false)
{
    public bool IsolateOccurrence { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public PDFStudio.Core.Editing.ImageXObjectStream? SelectedImage { get; init; }
}
