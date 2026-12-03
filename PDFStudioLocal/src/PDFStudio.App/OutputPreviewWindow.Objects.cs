using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class OutputPreviewWindow
{
    private sealed record ProofObject(string Name, ModelBounds Bounds, string Description);
    private PageModel? _objectPage;
    private Point _cursor = new(0.5, 0.5);
    internal Task CurrentWork => _work;

    private void ToggleInspection(object sender, RoutedEventArgs e)
    {
        bool enabled = InspectObjects.IsChecked == true;
        Inspector.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        Proof.Focusable = enabled;
        Proof.Cursor = enabled ? Cursors.Cross : null;
        ClearObjectSelection();
        if (enabled && IsLoaded && Controls.IsEnabled && _plates.Count > 0) _work = LoadObjectsAsync();
    }

    private void ClearObjectSelection()
    {
        ObjectsAtPoint.ItemsSource = null;
        ObjectsAtPoint.Visibility = ObjectFrame.Visibility = Visibility.Collapsed;
        ObjectInfo.Text = "Clique na página para inspecionar. Pelo teclado, use as setas na prévia e pressione Enter.";
        _cursor = new Point(0.5, 0.5);
    }

    private async Task LoadObjectsAsync()
    {
        if (_objectPage?.PageIndex == _page - 1) return;
        Controls.IsEnabled = false;
        ObjectInfo.Text = "Lendo os objetos desta página…";
        try
        {
            var token = _cancel.Token;
            var page = await Task.Run(() => PdfAnalyzer.ReadSelectedPages(_activeSource, [_page], token, includePrintOutlines: true).Single(), token);
            token.ThrowIfCancellationRequested();
            _objectPage = page;
            ClearObjectSelection();
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex) { ObjectInfo.Text = ex.Message; }
        finally { Controls.IsEnabled = true; }
    }

    private void PickObject(object sender, MouseButtonEventArgs e)
    {
        if (InspectObjects.IsChecked != true) return;
        Proof.Focus();
        InspectPoint(e.GetPosition(Proof));
        e.Handled = true;
    }

    private void InspectWithKeyboard(object sender, KeyEventArgs e)
    {
        if (InspectObjects.IsChecked != true || Proof.ActualWidth <= 0 || Proof.ActualHeight <= 0) return;
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.05 : 0.01;
        var point = _cursor;
        switch (e.Key)
        {
            case Key.Left: point.X -= step; break;
            case Key.Right: point.X += step; break;
            case Key.Up: point.Y -= step; break;
            case Key.Down: point.Y += step; break;
            case Key.Enter: break;
            default: return;
        }
        InspectPoint(new Point(Math.Clamp(point.X,0,1) * Proof.ActualWidth, Math.Clamp(point.Y,0,1) * Proof.ActualHeight));
        e.Handled = true;
    }

    internal void InspectPoint(Point position)
    {
        if (InspectObjects.IsChecked != true || !Controls.IsEnabled || _objectPage is not { } page ||
            _plates.Count == 0 || Proof.ActualWidth <= 0 || Proof.ActualHeight <= 0) return;
        _cursor = new Point(Math.Clamp(position.X / Proof.ActualWidth,0,1), Math.Clamp(position.Y / Proof.ActualHeight,0,1));
        var point = new ModelPoint(_cursor.X * page.WidthPt, (1 - _cursor.Y) * page.HeightPt);
        var bitmap = _plates[0].Image;
        int x = Math.Min(bitmap.PixelWidth - 1,(int)(_cursor.X * bitmap.PixelWidth));
        int y = Math.Min(bitmap.PixelHeight - 1,(int)(_cursor.Y * bitmap.PixelHeight));
        Reading.Text = InkAt(y * bitmap.PixelWidth + x);
        var hits = ObjectsUnderPoint(page,point).ToArray();
        ObjectsAtPoint.ItemsSource = hits;
        ObjectsAtPoint.Visibility = hits.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (hits.Length == 0)
            ObjectInfo.Text = $"Nenhum objeto identificado neste ponto ({point.X:0.#}, {point.Y:0.#} pt).";
        else ObjectsAtPoint.SelectedIndex = 0;
    }

    private static IEnumerable<ProofObject> ObjectsUnderPoint(PageModel page, ModelPoint point)
    {
        foreach (var t in page.TextObjects.Where(t => t.Quad.Contains(point.X,point.Y)))
        {
            var d = TextObjectDescription.From(t);
            string visibility = t.IsInvisible ? " · Texto invisível" : "";
            yield return new($"Texto · {t.Id}", t.BoundingBox,
                $"{t.CurrentText}\nFonte {d.FontName} · {d.FontSize} · {d.FontEmbedding}{visibility}\nCor {d.ColorSpace} · {d.ColorOperator} · {d.Color}");
        }
        foreach (var image in page.ImageObjects.Where(i => ImageObjectHitTester.DisplayQuad(i).Contains(point.X,point.Y)))
        {
            string resolution = image.EffectiveResolution is { } dpi
                ? $"{dpi.Horizontal:0.#} × {dpi.Vertical:0.#} ppi" : "Resolução indeterminada";
            string filters = image.Filters.Count == 0 ? "" : " · " + string.Join(", ",image.Filters);
            string mask = image.IsImageMask ? " · Máscara de imagem" : image.HasTransparencyMask ? " · Máscara de transparência" : "";
            string resource = image.IsInline ? "Imagem inline" : $"Recurso /{image.ResourceName}";
            if (image.XObjectObjectNumber > 0) resource += $" · Objeto PDF {image.XObjectObjectNumber}";
            yield return new($"Imagem · {image.Id}", image.BoundingBox,
                $"{image.WidthInSamples} × {image.HeightInSamples} px · {resolution}\n{image.ColorSpace ?? "Espaço de cor indeterminado"} · {image.BitsPerComponent} bits por componente{filters}{mask}\n{resource}");
        }
        foreach (var path in page.VectorPaths.Where(v => VectorOutlineHitTester.Contains(v,point,0)))
        {
            var lines = new List<string>();
            if (path.IsFilled) lines.Add("Preenchimento · " + DescribeInk(path.Source, path.Source?.FillInk));
            if (path.IsStroked) lines.Add($"Contorno de {path.LineWidth:0.##} pt · {DescribeInk(path.Source, path.Source?.StrokeInk)}");
            if (path.Source?.HasExplicitClip == true) lines.Add("Recorte no fluxo de desenho");
            yield return new($"Desenho · {path.Id}",path.BoundingBox,string.Join(Environment.NewLine,lines));
        }
    }

    private static string DescribeInk(VectorPaintSource? source, string? ink)
    {
        if (ink == null) return source == null ? "Cor original indeterminada" : "Cor padrão do fluxo";
        var op = ink.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return op switch
        {
            "k" or "K" => $"CMYK · {ink}",
            "rg" or "RG" => $"RGB · {ink}",
            "g" or "G" => $"Cinza · {ink}",
            _ => ink
        };
    }

    private void SelectInspectedObject(object sender, SelectionChangedEventArgs e)
    {
        if (ObjectsAtPoint.SelectedItem is ProofObject hit)
        {
            var b = hit.Bounds;
            ObjectInfo.Text = $"{hit.Description}\nPosição ({b.Left:0.##}, {b.Bottom:0.##}) pt · tamanho {b.Width:0.##} × {b.Height:0.##} pt";
        }
        PositionObjectFrame();
    }

    private void ProofResized(object sender, SizeChangedEventArgs e) => PositionObjectFrame();

    private void PositionObjectFrame()
    {
        if (ObjectFrame == null) return;
        if (ObjectsAtPoint.SelectedItem is not ProofObject hit || _objectPage is not { WidthPt: > 0, HeightPt: > 0 } page)
        {
            ObjectFrame.Visibility = Visibility.Collapsed;
            return;
        }
        double sx = Proof.ActualWidth / page.WidthPt, sy = Proof.ActualHeight / page.HeightPt;
        Canvas.SetLeft(ObjectFrame, hit.Bounds.Left * sx);
        Canvas.SetTop(ObjectFrame, (page.HeightPt - hit.Bounds.Top) * sy);
        ObjectFrame.Width = Math.Max(1, hit.Bounds.Width * sx);
        ObjectFrame.Height = Math.Max(1, hit.Bounds.Height * sy);
        ObjectFrame.Visibility = Visibility.Visible;
    }
}
