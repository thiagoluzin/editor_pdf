using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

/// <summary>Um alinhamento oferecido no controle, com o rotulo que o usuario le.</summary>
/// <remarks>
/// Existe porque o <c>ComboBox</c> precisa de um <c>DisplayMemberPath</c>: sem
/// ele o usuario leria <c>Justified</c>, que e o nome do <i>enum</i> e nao o que
/// ele pediu.
/// </remarks>
public sealed record AlignmentChoice(TextAlignment Value, string Label);

/// <summary>
/// Estado do painel do bloco de texto <b>novo</b>: o texto digitado, o estilo
/// escolhido e a resposta do motor (S11d).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aqui nao ha regra de negocio, e isso e proposital.</b> O projeto de teste
/// de unidade nao referencia <c>PDFStudio.UI</c>, entao qualquer decisao escrita
/// aqui nasce sem teste — a armadilha nº 8 da S09, que a S11c repetiu do lado do
/// shell. Quem decide se a caixa serve, qual o id do bloco, se o texto cabe e
/// qual o motivo da recusa e <see cref="TextInsertionPlanner"/>, no Core, onde ha
/// teste. Este objeto so:
/// </para>
/// <list type="number">
///   <item><description>guarda o que o usuario escolheu nos controles;</description></item>
///   <item><description>monta o <see cref="TextInsertionDraft"/> e pede a previa;</description></item>
///   <item><description>mostra o resultado e, no Aplicar, entrega o pedido a quem sabe empilhar o comando.</description></item>
/// </list>
/// <para>
/// <b>Diferenca que importa em relacao ao painel da S11c.</b> Ali o pedido era um
/// <i>delta</i> sobre um objeto que ja existia (campo nulo = "igual ao original").
/// Aqui <b>nao ha objeto de origem</b>: todo campo e obrigatorio, e o texto
/// digitado e o proprio pedido. Por isso nao existe "estado misto" a resolver —
/// o que existe e "ainda nao digitou", que o planejador trata como
/// <see cref="TextInsertionPreview.IsNoOp"/> e nao como recusa.
/// </para>
/// <para>
/// <b>O texto sobrevive ao fechamento da caixa no lugar.</b> O usuario digita na
/// pagina (o mesmo padrao da S11) e o <c>Enter</c> traz o texto para ca; depois
/// disso ele pode mexer em corpo, cor e alinhamento com o texto ja escrito. Se o
/// texto morasse so na caixa da pagina, mudar o estilo exigiria digitar de novo.
/// </para>
/// <para>
/// <b>A lista de fontes e pedida sob demanda.</b> <c>WindowsFontCatalog</c> abre
/// ~130 arquivos <c>.ttf</c> na primeira leitura; faze-lo no construtor
/// congelaria a abertura da janela.
/// </para>
/// </remarks>
public sealed partial class TextInsertionPanelViewModel : ObservableObject
{
    private readonly IFontCatalog _catalog;

    private ITextEngine? _engine;
    private PageModel? _page;
    private ModelBounds _box;
    private bool _hasBox;

    /// <summary>
    /// Quem aplica de verdade: recebe o pedido e devolve o <b>id do bloco
    /// criado</b>, ou <c>null</c> quando nao deu. Injetado pelo
    /// <see cref="PdfViewerViewModel"/>, que e quem tem a <c>CommandStack</c> e
    /// quem sabe calcular o id.
    /// </summary>
    private Func<TextInsertionDraft, string?>? _apply;

    private bool _familiesLoaded;
    private bool _suppressRefresh;

    private string _text = string.Empty;
    private string? _family;
    private double _sizePt = TextInsertionPlanner.DefaultFontSizePt;
    private byte _red;
    private byte _green;
    private byte _blue;
    private AlignmentChoice _alignment;
    private double _lineSpacingPt;

    private TextInsertionPreview _preview = TextInsertionPreview.Empty;
    private string? _message;
    private string? _confirmation;
    private bool _isRefused;

    public TextInsertionPanelViewModel(IFontCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;

        Alignments = [.. TextInsertionPlanner.Alignments.Select(
            a => new AlignmentChoice(a, TextInsertionPlanner.AlignmentLabel(a)))];

        _alignment = Alignments[0];
        ApplyCommand = new RelayCommand(Apply, CanApply);
    }

    /// <summary>Familias oferecidas (instaladas; sem documento de origem).</summary>
    public ObservableCollection<FontChoice> Families { get; } = [];

    /// <summary>Alinhamentos oferecidos, ja com rotulo legivel.</summary>
    public IReadOnlyList<AlignmentChoice> Alignments { get; }

    /// <summary>Empilha o bloco novo. Desabilitado quando nao ha o que aplicar.</summary>
    public IRelayCommand ApplyCommand { get; }

    /// <summary>Verdadeiro quando ha uma caixa arrastada esperando texto.</summary>
    public bool HasBox => _hasBox;

    /// <summary>Texto do bloco novo. <c>Enter</c> na pagina traz o texto para ca.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    /// <summary>Familia escolhida.</summary>
    public string? Family
    {
        get => _family;
        set
        {
            if (SetProperty(ref _family, value))
            {
                Refresh();
            }
        }
    }

    /// <summary>Corpo escolhido, em <b>pontos</b>.</summary>
    /// <remarks>
    /// <b>Pontos, nao pixels.</b> O <c>Tf</c> gravado e em pontos; o
    /// <c>FontSizePx</c> da caixa de edicao na pagina e pontos <b>vezes o
    /// zoom</b>. Expor pixels aqui faria o mesmo campo valer 12 a 100% e 36 a
    /// 300%.
    /// </remarks>
    public double SizePt
    {
        get => _sizePt;
        set
        {
            if (SetProperty(ref _sizePt, value))
            {
                Refresh();
            }
        }
    }

    public byte Red
    {
        get => _red;
        set
        {
            if (SetProperty(ref _red, value))
            {
                NotifyColor();
                Refresh();
            }
        }
    }

    public byte Green
    {
        get => _green;
        set
        {
            if (SetProperty(ref _green, value))
            {
                NotifyColor();
                Refresh();
            }
        }
    }

    public byte Blue
    {
        get => _blue;
        set
        {
            if (SetProperty(ref _blue, value))
            {
                NotifyColor();
                Refresh();
            }
        }
    }

    /// <summary>Amostra da cor escolhida.</summary>
    public Brush ColorBrush => new SolidColorBrush(Color.FromRgb(_red, _green, _blue));

    /// <summary>Cor escolhida em hexadecimal, para conferir por leitura.</summary>
    /// <remarks>
    /// <b>Existe porque a evidencia visual e lida por pixel.</b> Julgar "a cor e
    /// vermelha" pela amostra de 18 px ao lado de um rotulo e adivinhacao; o
    /// hexadecimal e o mesmo numero que o modelo vai gravar.
    /// </remarks>
    public string ColorHex => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"#{_red:X2}{_green:X2}{_blue:X2}");

    /// <summary>Cor escolhida, como o modelo entende.</summary>
    public ModelColor SelectedColor
    {
        get => new(255, _red, _green, _blue);
        set
        {
            if (_red == value.R && _green == value.G && _blue == value.B)
            {
                return;
            }

            _red = value.R;
            _green = value.G;
            _blue = value.B;
            OnPropertyChanged(nameof(Red));
            OnPropertyChanged(nameof(Green));
            OnPropertyChanged(nameof(Blue));
            NotifyColor();
            Refresh();
        }
    }

    /// <summary>Alinhamento escolhido no controle.</summary>
    public AlignmentChoice Alignment
    {
        get => _alignment;
        set
        {
            if (value is not null && SetProperty(ref _alignment, value))
            {
                Refresh();
            }
        }
    }

    /// <summary>Entrelinha em pontos; zero usa 1,2 em (padrao do motor).</summary>
    public double LineSpacingPt
    {
        get => _lineSpacingPt;
        set
        {
            if (SetProperty(ref _lineSpacingPt, value))
            {
                Refresh();
            }
        }
    }

    /// <summary>Previa da ultima consulta ao motor.</summary>
    public TextInsertionPreview Preview
    {
        get => _preview;
        private set
        {
            if (SetProperty(ref _preview, value))
            {
                OnPropertyChanged(nameof(PreviewDescription));
                OnPropertyChanged(nameof(CanApplyNow));
                OnPropertyChanged(nameof(ShowsWarning));
            }
        }
    }

    /// <summary>O que o painel mostra sobre a consequencia do pedido.</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>O motor recusou o bloco pedido.</summary>
    public bool IsRefused
    {
        get => _isRefused;
        private set
        {
            if (SetProperty(ref _isRefused, value))
            {
                OnPropertyChanged(nameof(ShowsWarning));
            }
        }
    }

    /// <summary>
    /// Confirmacao do ultimo bloco criado, ou <c>null</c>.
    /// </summary>
    /// <remarks>
    /// <b>Existe porque o bitmap da pagina nao muda ao aplicar.</b> O PDFium
    /// desenha o arquivo em disco, entao sem esta linha o usuario clica em
    /// "Aplicar bloco", nada muda na folha e ele conclui que nao aconteceu — o
    /// mesmo defeito que a S11c encontrou na barra de status. Traz o <b>id</b> do
    /// bloco, que e o que o inspetor e o journal vao mostrar.
    /// </remarks>
    public string? Confirmation
    {
        get => _confirmation;
        private set => SetProperty(ref _confirmation, value);
    }

    /// <summary>
    /// O motor aceita, mas com ressalva (fonte embutida, justificacao que
    /// recuou). Separado de <see cref="IsRefused"/> porque sao dois avisos
    /// diferentes: um impede, o outro so informa o custo.
    /// </summary>
    public bool ShowsWarning => !_isRefused && _preview.HasWarning;

    /// <summary>Descricao do pedido, ou vazio quando ainda nao ha pedido.</summary>
    public string PreviewDescription => _preview.IsNoOp ? string.Empty : _preview.Description;

    /// <summary>
    /// Aviso <b>obrigatorio</b>: custo da fonte inteira e bitmap que nao muda.
    /// </summary>
    /// <remarks>
    /// Vem do Core (<see cref="TextInsertionPlanner.Notice"/>) para o numero
    /// medido na S14 nao poder ser suavizado sem um teste reclamar.
    /// </remarks>
    public string Notice => TextInsertionPlanner.Notice;

    /// <summary>Descricao da caixa arrastada, em pontos, para conferir por leitura.</summary>
    public string BoxText => _hasBox
        ? string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"Caixa: {_box.Width:0.#} x {_box.Height:0.#} pt em ({_box.Left:0.#}, {_box.Bottom:0.#})")
        : "Arraste uma caixa sobre a página para começar.";

    /// <summary>Ha o que aplicar: o motor aceitou e ha texto digitado.</summary>
    /// <remarks>
    /// <b>"Nada a inserir" nao e recusa.</b> Sao estados diferentes e o usuario
    /// precisa distinguir: recusa tem motivo e o painel pinta de vermelho; "nada
    /// a inserir" e so um botao desabilitado, porque ele ainda nao escreveu nada.
    /// </remarks>
    public bool CanApplyNow => _hasBox && _preview.CanApply && !_preview.IsNoOp;

    /// <summary>
    /// Entrega ao painel a caixa arrastada, a pagina e quem empilha o comando.
    /// </summary>
    /// <remarks>
    /// <b>Preserva o estilo e limpa o texto.</b> A familia, o corpo, a cor, o
    /// alinhamento e a entrelinha sao a escolha do usuario e valem para o
    /// proximo bloco; o texto, nao — repeti-lo automaticamente faria o segundo
    /// arrasto inserir uma copia que ele nao pediu.
    /// </remarks>
    public void Load(
        PageModel page,
        ModelBounds box,
        ITextEngine engine,
        Func<TextInsertionDraft, string?> apply)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(apply);

        _page = page;
        _box = box;
        _hasBox = true;
        _engine = engine;
        _apply = apply;

        EnsureFamilies();
        OnPropertyChanged(nameof(HasBox));
        OnPropertyChanged(nameof(BoxText));

        // Sem esta supressao o campo limpo dispararia uma previa que o Refresh
        // logo abaixo repete — e o motor rodaria duas vezes por arrasto.
        _suppressRefresh = true;
        try
        {
            _text = string.Empty;
            _confirmation = null;
        }
        finally
        {
            _suppressRefresh = false;
        }

        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Confirmation));
        Refresh();
    }

    /// <summary>Fecha o pedido: nenhuma caixa esperando texto.</summary>
    public void Clear()
    {
        _page = null;
        _engine = null;
        _apply = null;
        _box = default;
        _hasBox = false;

        Preview = TextInsertionPreview.Empty;
        Message = null;
        IsRefused = false;
        Confirmation = null;

        OnPropertyChanged(nameof(HasBox));
        OnPropertyChanged(nameof(BoxText));
        OnPropertyChanged(nameof(PreviewDescription));
        OnPropertyChanged(nameof(CanApplyNow));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Recalcula a previa a partir do estado atual dos controles.
    /// </summary>
    /// <remarks>
    /// <b>Nao toca no modelo.</b> A previa consulta o motor
    /// (<c>PlanInsertion</c>) e descarta o plano: nada entra em
    /// <c>InsertedTextObjects</c> antes do Aplicar. E por isso que ela pode rodar
    /// a cada mudanca de campo.
    /// </remarks>
    public void Refresh()
    {
        if (_suppressRefresh || !_hasBox || _page is null || _engine is null)
        {
            return;
        }

        Preview = TextInsertionPlanner.Preview(_page, _box, Draft(), _engine);

        Message = Preview.Message;
        IsRefused = Preview.IsRefused;
        ApplyCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanApplyNow));
    }

    /// <summary>O pedido montado a partir dos controles.</summary>
    public TextInsertionDraft Draft() => new(
        _text,
        _family,
        _sizePt,
        SelectedColor,
        _alignment.Value,
        _lineSpacingPt);

    private void Apply()
    {
        if (!CanApplyNow || _apply is null)
        {
            return;
        }

        // Quem empilha e o PdfViewerViewModel; o comando valida de novo no
        // construtor e pode lancar, e ai ele mesmo publica o motivo.
        if (_apply(Draft()) is not { } id)
        {
            return;
        }

        // <b>A caixa continua valendo</b> — ela e o alvo atual ate o usuario
        // arrastar outra, e deixa-la desenhada e a unica confirmacao visual
        // possivel antes de Salvar (o bitmap da pagina e o do arquivo). O
        // <b>texto</b>, sim, e limpo: mante-lo faria o proximo "Aplicar" inserir
        // uma copia que o usuario nao pediu.
        _suppressRefresh = true;
        try
        {
            _text = string.Empty;
            _confirmation = $"Bloco {id} criado. Use Salvar (Ctrl+S) para gravar no arquivo.";
        }
        finally
        {
            _suppressRefresh = false;
        }

        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Confirmation));
        Refresh();
    }

    private bool CanApply() => CanApplyNow;

    private void NotifyColor()
    {
        OnPropertyChanged(nameof(ColorBrush));
        OnPropertyChanged(nameof(ColorHex));
        OnPropertyChanged(nameof(SelectedColor));
    }

    private void EnsureFamilies()
    {
        if (_familiesLoaded)
        {
            return;
        }

        // Sem familias do documento: um bloco novo nao tem objeto de origem de
        // onde herdar uma familia que nao esteja instalada.
        foreach (var escolha in _catalog.BuildChoices(documentFamilies: null))
        {
            Families.Add(escolha);
        }

        _familiesLoaded = true;

        // Nasce na primeira familia que o motor consegue embutir, e nao na
        // primeira da lista: uma familia sem arquivo localizavel faria o
        // primeiro "Aplicar" do usuario ser uma recusa que ele nao escolheu.
        if (_family is null)
        {
            _family = TextInsertionPlanner.DefaultFamily(Families);
            OnPropertyChanged(nameof(Family));
        }
    }
}
