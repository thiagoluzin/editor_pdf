using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

/// <summary>Cor nomeada da paleta, com descricao acessivel e pincel imutavel.</summary>
public sealed class TextColorSwatch
{
    public TextColorSwatch(string name, byte red, byte green, byte blue)
    {
        Color = new ModelColor(255, red, green, blue);
        Label = $"{name} ({Color})";
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(red, green, blue));
        brush.Freeze();
        Brush = brush;
    }

    public ModelColor Color { get; }
    public string Label { get; }
    public Brush Brush { get; }
}

/// <summary>Seletor compartilhado; nao conhece o motor nem a pilha de edicoes.</summary>
public partial class TextColorPalette : UserControl
{
    public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(
        nameof(SelectedColor), typeof(ModelColor), typeof(TextColorPalette),
        new FrameworkPropertyMetadata(ModelColor.Black, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public TextColorPalette()
    {
        SelectColorCommand = new RelayCommand<TextColorSwatch>(SelectColor);
        InitializeComponent();
    }

    public ModelColor SelectedColor
    {
        get => (ModelColor)GetValue(SelectedColorProperty);
        set => SetValue(SelectedColorProperty, value);
    }

    public IReadOnlyList<TextColorSwatch> Colors { get; } = Array.AsReadOnly<TextColorSwatch>(
    [
        new("Preto", 0, 0, 0),
        new("Cinza", 128, 128, 128),
        new("Branco", 255, 255, 255),
        new("Vermelho", 255, 0, 0),
        new("Laranja", 255, 128, 0),
        new("Amarelo", 255, 255, 0),
        new("Verde", 0, 128, 0),
        new("Turquesa", 0, 128, 128),
        new("Azul", 0, 0, 255),
        new("Azul escuro", 0, 0, 128),
        new("Roxo", 128, 0, 128),
        new("Rosa", 255, 0, 128),
    ]);

    public IRelayCommand<TextColorSwatch> SelectColorCommand { get; }
    public event EventHandler? SwatchSelected;

    private void SelectColor(TextColorSwatch? swatch)
    {
        if (swatch is not null)
        {
            // SetValue removeria o binding; SetCurrentValue permite escolher
            // varias cores e continuar recebendo RGB/carregamento do painel.
            SetCurrentValue(SelectedColorProperty, swatch.Color);
            SwatchSelected?.Invoke(this,EventArgs.Empty);
        }
    }
}
