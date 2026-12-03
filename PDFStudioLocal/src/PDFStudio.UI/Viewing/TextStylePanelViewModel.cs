using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Estado dos controles de estilo do bloco selecionado: familia, corpo e cor
/// (S11c).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aqui nao ha regra de negocio, e isso e proposital.</b> Este projeto
/// (WPF) nao e referenciado pelo projeto de teste de unidade, entao qualquer
/// decisao escrita aqui nasce sem teste — e foi exatamente o que a armadilha
/// nº 8 da S09 proibiu quando fechou duas regras de editabilidade na interface.
/// Quem decide se a troca e aplicavel, qual o nivel e qual o motivo da recusa e
/// <see cref="TextStylePlanner"/>, no Core. Este objeto so:
/// </para>
/// <list type="number">
///   <item><description>guarda o que o usuario escolheu nos controles;</description></item>
///   <item><description>pede a diferenca e a previa ao planejador;</description></item>
///   <item><description>mostra o resultado e, no Aplicar, entrega o pedido a quem sabe empilhar o comando.</description></item>
/// </list>
/// <para>
/// <b>O pedido e um DELTA, nao o estado dos tres controles.</b> Se os tres
/// campos fossem enviados sempre, trocar a cor de um texto tambem pediria troca
/// de fonte — e a S14 mediu 570 KB de fonte embutida por troca de fonte. Quem
/// calcula a diferenca e <see cref="TextStylePlanner.DeltaRequest"/>, no Core,
/// onde ha teste.
/// </para>
/// <para>
/// <b>A lista de fontes e pedida sob demanda.</b> <c>WindowsFontCatalog</c> abre
/// ~130 arquivos <c>.ttf</c> na primeira leitura; faze-lo no construtor
/// congelaria a abertura da janela. A lista e montada quando o painel aparece
/// com um objeto selecionado.
/// </para>
/// </remarks>
public sealed partial class TextStylePanelViewModel : ObservableObject
{
    private readonly IFontCatalog _catalog;

    private ITextEngine? _engine;
    private TextObject? _target;
    private IReadOnlyList<ModelBounds>? _obstacles;

    /// <summary>
    /// Quem aplica de verdade: recebe o pedido e a previa, devolve verdadeiro
    /// quando empilhou o comando. Injetado pelo <see cref="PdfViewerViewModel"/>,
    /// que e quem tem a <c>CommandStack</c>.
    /// </summary>
    private Func<TextStyleRequest, TextStylePreview, bool>? _apply;

    private bool _familiesLoaded;
    private (string? Family, double? Size, ModelColor? Color) _loadedStyle;
    private bool _suppressRefresh;

    private string? _family;
    private double _sizePt;
    private byte _red = 0;
    private byte _green = 0;
    private byte _blue = 0;

    private TextStylePreview _preview = TextStylePreview.Empty;
    private string? _message;
    private bool _isRefused;

    public TextStylePanelViewModel(IFontCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        ApplyCommand = new RelayCommand(Apply, CanApply);
    }

    /// <summary>Familias oferecidas (instaladas + as do documento).</summary>
    public System.Collections.ObjectModel.ObservableCollection<FontChoice> Families { get; } = [];

    /// <summary>Empilha a troca de estilo. Desabilitado quando nao ha o que aplicar.</summary>
    public IRelayCommand ApplyCommand { get; }

    /// <summary>Verdadeiro quando ha um bloco de texto selecionado para estilizar.</summary>
    public bool HasTarget => _target is not null;

    /// <summary>Familia escolhida no controle.</summary>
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
    /// <c>FontSizePx</c> da caixa de edicao inline e pontos <b>vezes o zoom</b>.
    /// Expor pixels aqui faria o mesmo campo valer 14 a 100% e 42 a 300%.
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
                OnPropertyChanged(nameof(ColorBrush));
                OnPropertyChanged(nameof(ColorHex));
                OnPropertyChanged(nameof(SelectedColor));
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
                OnPropertyChanged(nameof(ColorBrush));
                OnPropertyChanged(nameof(ColorHex));
                OnPropertyChanged(nameof(SelectedColor));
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
                OnPropertyChanged(nameof(ColorBrush));
                OnPropertyChanged(nameof(ColorHex));
                OnPropertyChanged(nameof(SelectedColor));
                Refresh();
            }
        }
    }

    /// <summary>Amostra da cor escolhida.</summary>
    public Brush ColorBrush => new SolidColorBrush(Color.FromRgb(_red, _green, _blue));

    /// <summary>
    /// Cor escolhida em hexadecimal, para conferir por leitura.
    /// </summary>
    /// <remarks>
    /// <b>Existe porque a evidencia visual e lida por pixel.</b> Julgar "a cor e
    /// vermelha" pela amostra de 18 px ao lado de um rotulo e adivinhacao; o
    /// hexadecimal e o mesmo numero que o modelo vai gravar, e da para conferir
    /// caractere por caractere numa captura ampliada.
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

            // Uma escolha de paleta e uma mudanca, nao tres previas com
            // cores intermediarias. O motor continua decidindo se aplica.
            _red = value.R;
            _green = value.G;
            _blue = value.B;
            OnPropertyChanged(nameof(Red));
            OnPropertyChanged(nameof(Green));
            OnPropertyChanged(nameof(Blue));
            OnPropertyChanged(nameof(ColorBrush));
            OnPropertyChanged(nameof(ColorHex));
            OnPropertyChanged(nameof(SelectedColor));
            Refresh();
        }
    }

    /// <summary>Previa da ultima consulta ao motor.</summary>
    public TextStylePreview Preview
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

    /// <summary>O que o painel mostra sobre a consequencia da troca.</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>O motor recusou a troca pedida.</summary>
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
    /// O motor aceita, mas com ressalva (fonte embutida, reflow, justificacao que
    /// recuou). Separado de <see cref="IsRefused"/> porque sao dois avisos
    /// diferentes: um impede, o outro so informa o custo.
    /// </summary>
    public bool ShowsWarning => !_isRefused && _preview.HasWarning;

    /// <summary>Descricao do pedido ("Estilo: cor #FF0000"), ou vazio.</summary>
    public string PreviewDescription => _preview.IsNoOp ? string.Empty : _preview.Description;

    /// <summary>
    /// Ha o que aplicar: o motor aceitou e o pedido muda alguma coisa.
    /// </summary>
    /// <remarks>
    /// <b>"Nada a mudar" nao e recusa.</b> Sao estados diferentes e o usuario
    /// precisa distinguir: recusa tem motivo e o painel pinta de vermelho;
    /// "nada a mudar" e so um botao desabilitado, porque o usuario ainda nao
    /// mexeu em nada.
    /// </remarks>
    public bool CanApplyNow => _preview.CanApply && !_preview.IsNoOp;

    /// <summary>
    /// Carrega os valores do bloco selecionado e consulta o motor.
    /// </summary>
    /// <remarks>
    /// <b>Os controles nascem no estilo EFETIVO do objeto</b>
    /// (<c>Current*</c> quando houver, senao o valor do arquivo), porque e isso
    /// que o usuario ve na tela do PDF. Nascer no valor cru faria o painel
    /// mostrar "0 pt" num texto de 12 pt.
    /// </remarks>
    public void Load(
        TextObject? target,
        ITextEngine engine,
        IReadOnlyList<ModelBounds>? obstacles,
        Func<TextStyleRequest, TextStylePreview, bool> apply)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(apply);

        _engine = engine;
        _target = target;
        _obstacles = obstacles;
        _apply = apply;

        OnPropertyChanged(nameof(HasTarget));

        if (target is null)
        {
            ClearValues();
            return;
        }

        EnsureFamilies(target);
        _loadedStyle = (target.CurrentFontFamily, target.CurrentFontSize, target.CurrentFillColor);

        // Os setters disparam Refresh() a cada campo; sem esta supressao a
        // previa seria recalculada quatro vezes e o motor rodaria a cada uma.
        _suppressRefresh = true;
        try
        {
            _family = TextStylePlanner.EffectiveFamily(target);
            _sizePt = TextStylePlanner.EffectiveFontSize(target);
            var cor = TextStylePlanner.EffectiveFillColor(target);
            _red = cor.R;
            _green = cor.G;
            _blue = cor.B;
        }
        finally
        {
            _suppressRefresh = false;
        }

        OnPropertyChanged(nameof(Family));
        OnPropertyChanged(nameof(SizePt));
        OnPropertyChanged(nameof(Red));
        OnPropertyChanged(nameof(Green));
        OnPropertyChanged(nameof(Blue));
        OnPropertyChanged(nameof(ColorBrush));
        OnPropertyChanged(nameof(ColorHex));
        OnPropertyChanged(nameof(SelectedColor));

        Refresh();
    }

    internal void RefreshAppliedStyle()
    {
        if (_target is { } t && _engine != null && _apply != null &&
            _loadedStyle != (t.CurrentFontFamily, t.CurrentFontSize, t.CurrentFillColor)) Load(t, _engine, _obstacles, _apply);
    }

    /// <summary>Esvazia o painel (nenhum objeto selecionado).</summary>
    public void Clear()
    {
        _target = null;
        _engine = null;
        _obstacles = null;
        ClearValues();
        OnPropertyChanged(nameof(HasTarget));
    }

    /// <summary>
    /// Recalcula a previa a partir do estado atual dos controles.
    /// </summary>
    /// <remarks>
    /// <b>Nao empilha nada.</b> A previa consulta o motor
    /// (<c>EditWithStyle</c>) e descarta o plano: o modelo continua intocado ate
    /// o Aplicar. E por isso que ela pode rodar a cada mudanca de controle.
    /// </remarks>
    public void Refresh()
    {
        if (_suppressRefresh || _target is null || _engine is null)
        {
            return;
        }

        Preview = TextStylePlanner.Preview(
            _target, _family, FamilyFilePath(), _sizePt, SelectedColor, _engine, _obstacles);

        Message = Preview.Message;
        IsRefused = Preview.IsRefused;
        ApplyCommand.NotifyCanExecuteChanged();
    }

    private void Apply()
    {
        if (_target is null || _apply is null || !CanApplyNow)
        {
            return;
        }

        // Quem empilha e o PdfViewerViewModel; se ele recusar (o comando valida
        // de novo no construtor e pode lancar), o painel so mostra o motivo.
        if (!_apply(_preview.Request, _preview))
        {
            return;
        }

        // O estilo efetivo mudou: reler os valores faz o painel sair de
        // "alterado" para "igual ao atual", e o botao desabilita sozinho.
        var engine = _engine;
        var obstacles = _obstacles;
        var apply = _apply;
        if (engine is not null && apply is not null)
        {
            Load(_target, engine, obstacles, apply);
        }
    }

    private bool CanApply() => CanApplyNow;

    private void ClearValues()
    {
        _family = null;
        _sizePt = 0;
        _red = _green = _blue = 0;
        Preview = TextStylePreview.Empty;
        Message = null;
        IsRefused = false;

        OnPropertyChanged(nameof(Family));
        OnPropertyChanged(nameof(SizePt));
        OnPropertyChanged(nameof(Red));
        OnPropertyChanged(nameof(Green));
        OnPropertyChanged(nameof(Blue));
        OnPropertyChanged(nameof(ColorBrush));
        OnPropertyChanged(nameof(ColorHex));
        OnPropertyChanged(nameof(SelectedColor));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Arquivo da familia escolhida, para o motor embutir como <c>/FontFile2</c>.
    /// </summary>
    /// <remarks>
    /// <b>Familia sem arquivo nao vira troca de fonte.</b> Se a familia veio do
    /// proprio documento (ou nao esta instalada), <c>FilePath</c> e nulo — o
    /// pedido sai so com a familia e o motor recusa com motivo legivel, que e o
    /// comportamento correto: melhor recusar do que gravar um <c>/Font</c>
    /// apontando para nada.
    /// </remarks>
    private string? FamilyFilePath()
    {
        if (string.IsNullOrEmpty(_family))
        {
            return null;
        }

        return Families.FirstOrDefault(f => string.Equals(f.Family, _family, StringComparison.OrdinalIgnoreCase))
            is { } choice && choice.CanEmbed
            ? choice.GetEmbeddingPath()
            : null;
    }

    private void EnsureFamilies(TextObject target)
    {
        if (_familiesLoaded)
        {
            return;
        }

        var doDocumento = new[] { TextStylePlanner.EffectiveFamily(target) }
            .Where(f => !string.IsNullOrEmpty(f))
            .Select(f => f!);

        foreach (var escolha in _catalog.BuildChoices(doDocumento))
        {
            Families.Add(escolha);
        }

        _familiesLoaded = true;
    }
}
