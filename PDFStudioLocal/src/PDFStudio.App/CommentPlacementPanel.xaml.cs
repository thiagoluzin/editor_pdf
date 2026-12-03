using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Annotations;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

internal partial class CommentPlacementPanel : UserControl
{
    private readonly CommentSheet _sheet;
    private readonly Dictionary<int,Image> _images = [];
    private readonly Dictionary<int,Rectangle> _outlines = [];
    private readonly HashSet<int> _selected = [];
    private readonly Dictionary<int,CommentTransform> _offsets = [];
    private readonly Stack<Dictionary<int,CommentTransform>> _undo = new(), _redo = new();
    private readonly TaskCompletionSource<IReadOnlyDictionary<int,CommentTransform>?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Point? _start;
    private ModelPoint _drag;
    private int? _anchor;
    private bool _choosing;
    private readonly Ellipse _handle = new() { Fill=Brushes.DodgerBlue,
        Stroke=Brushes.White, StrokeThickness=1.5, Cursor=Cursors.Hand, ToolTip="Girar carimbo (R ou Shift+R)" };
    private int? _rotating;
    private double _startAngle, _previewAngle;
    private Point _handleCenter;
    internal Task<IReadOnlyDictionary<int,CommentTransform>?> Completion => _completion.Task;
    internal bool SaveAfterApply { get; private set; }

    internal CommentPlacementPanel(CommentSheet sheet)
    {
        InitializeComponent();
        _sheet = sheet;
        PageLabel.Content = $"Mover comentários · Página {sheet.Page}";
        Paper.Width = sheet.Width;
        Paper.Height = sheet.Height;
        Paper.LayoutTransform = new RotateTransform(sheet.Rotation);
        Paper.Children.Add(new Image { Source=sheet.Paper, Width=sheet.Width, Height=sheet.Height, Stretch=Stretch.Fill, IsHitTestVisible=false });
        foreach (var art in sheet.Art)
        {
            var layer = art.Layer;
            var image = new Image { Source=art.Image, Width=layer.Bounds.Width, Height=layer.Bounds.Height, Stretch=Stretch.Fill, IsHitTestVisible=false };
            if (layer.IsStamp)
            {
                image.RenderTransformOrigin = new(0.5,0.5);
                image.RenderTransform = new RotateTransform();
            }
            _images.Add(layer.Index,image);
            Paper.Children.Add(image);
        }
        foreach (var art in sheet.Art.Where(a => a.Layer.Movable))
        {
            var b = art.Layer.Bounds;
            var outline = new Rectangle { Width=b.Width, Height=b.Height, Stroke=Brushes.DodgerBlue, StrokeThickness=1.5, IsHitTestVisible=false };
            outline.RenderTransformOrigin = new(0.5,0.5);
            outline.RenderTransform = _images[art.Layer.Index].RenderTransform;
            _outlines.Add(art.Layer.Index,outline);
            Paper.Children.Add(outline);
        }
        Choose.ItemsSource = sheet.Art.Select(a => a.Layer).Where(l => l.Movable).ToArray();
        Paper.Children.Add(_handle);
        AutomationProperties.SetName(_handle,"Alça para girar carimbo");
        Loaded += (_,_) => Paper.Focus();
        Refresh();
    }

    private void Refresh()
    {
        _handle.Visibility = Visibility.Collapsed;
        foreach (var art in _sheet.Art)
        {
            int id = art.Layer.Index;
            int owner = art.Layer.OwnerIndex;
            var p = _offsets.GetValueOrDefault(owner);
            if (_selected.Contains(owner)) p = p.Offset(_drag.X,_drag.Y);
            double x = art.Layer.Bounds.Left+p.X, y = _sheet.Height-art.Layer.Bounds.Top-p.Y;
            Canvas.SetLeft(_images[id],x); Canvas.SetTop(_images[id],y);
            double angle = Angle(id);
            if (_images[id].RenderTransform is RotateTransform turn) turn.Angle = angle;
            if (_outlines.TryGetValue(id,out var outline))
            {
                Canvas.SetLeft(outline,x); Canvas.SetTop(outline,y);
                outline.Visibility = _selected.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
                if (art.Layer.IsStamp && _selected.Count == 1 && _selected.Contains(id))
                {
                    var center = new Point(x+outline.Width/2,y+outline.Height/2);
                    var matrix = new RotateTransform(angle,center.X,center.Y);
                    double pageWidth = _sheet.Rotation is 90 or 270 ? _sheet.Height : _sheet.Width;
                    double radius = PageZoom.Width>0 ? 8*pageWidth/PageZoom.Width : 8;
                    _handle.Width = _handle.Height = 2*radius;
                    _handle.StrokeThickness = radius/5;
                    double gap=radius*1.5;
                    var candidates = new[]{new Point(center.X,y-gap),new Point(center.X,y+outline.Height+gap),
                        new Point(x+outline.Width+gap,center.Y),new Point(x-gap,center.Y)};
                    var positions = candidates.Select(matrix.Transform);
                    _handleCenter = positions.FirstOrDefault(c => c.X>=radius && c.Y>=radius && c.X<=Paper.Width-radius && c.Y<=Paper.Height-radius,
                        new Point(Math.Clamp(center.X,0,Paper.Width),Math.Clamp(center.Y,0,Paper.Height)));
                    Canvas.SetLeft(_handle,_handleCenter.X-radius); Canvas.SetTop(_handle,_handleCenter.Y-radius);
                    _handle.Visibility = Visibility.Visible;
                    AutomationProperties.SetItemStatus(_handle,$"Giro de {angle:0.#} graus");
                }
            }
        }
        _choosing = true;
        Choose.SelectedItem = _selected.Count == 1 ? _sheet.Art.First(a => _selected.Contains(a.Layer.Index)).Layer : null;
        _choosing = false;
        AutomationProperties.SetItemStatus(Paper,$"{_selected.Count} comentário(s) selecionado(s)");
        Back.IsEnabled = _undo.Count > 0;
        Forward.IsEnabled = _redo.Count > 0;
        ApplyButton.IsEnabled = _offsets.Count > 0;
    }

    private void ChooseComment(object sender,SelectionChangedEventArgs e)
    {
        if (_choosing || Choose.SelectedItem is not CommentLayer layer) return;
        _selected.Clear(); _selected.Add(layer.Index); _anchor = layer.Index;
        Refresh();
        _images[layer.Index].BringIntoView();
        Paper.Focus();
    }

    private void ResizePage(object sender,SizeChangedEventArgs e) => SizePage();
    private void ChangeZoom(object sender,SelectionChangedEventArgs e)
    {
        if (PageZoom == null || _sheet == null) return;
        End(false);
        SizePage();
        if (_anchor is int id) Dispatcher.BeginInvoke(new Action(() => _images[id].BringIntoView()));
    }
    private void SizePage()
    {
        if (_sheet == null || Frame.ActualWidth <= 16 || Frame.ActualHeight <= 16) return;
        var (w,h) = _sheet.Rotation is 90 or 270 ? (_sheet.Height,_sheet.Width) : (_sheet.Width,_sheet.Height);
        var scale = Zoom.SelectedIndex switch { 1 => 1.5, 2 => 2, 3 => 3, _ => Math.Min((Frame.ActualWidth-17)/w,(Frame.ActualHeight-17)/h) };
        PageZoom.Width = Math.Max(1,w*scale);
        PageZoom.Height = Math.Max(1,h*scale);
        if (_handle.IsVisible) Refresh();
    }

    internal bool Begin(Point point,ModifierKeys modifiers)
    {
        End(false);
        if (_handle.IsVisible && (point-_handleCenter).Length <= _handle.Width/2 && modifiers == ModifierKeys.None)
        {
            _rotating = _selected.Single();
            _start = point;
            _startAngle = PointerAngle(point,_rotating.Value);
            _previewAngle = _offsets.GetValueOrDefault(_rotating.Value).Degrees;
            return true;
        }
        var hit = _sheet.Art.LastOrDefault(a =>
        {
            var delta = _offsets.GetValueOrDefault(a.Layer.OwnerIndex);
            var bounds = a.Layer.Bounds.Offset(delta.X,delta.Y);
            var local = new RotateTransform(-Angle(a.Layer.Index),bounds.CenterX,_sheet.Height-bounds.CenterY).Transform(point);
            return _outlines.ContainsKey(a.Layer.OwnerIndex) && bounds.Contains(local.X,_sheet.Height-local.Y);
        });
        if (hit == null) { _selected.Clear(); _anchor=null; Refresh(); return false; }
        int id = hit.Layer.OwnerIndex;
        if (modifiers.HasFlag(ModifierKeys.Shift) && _anchor is int anchor)
        {
            if (!modifiers.HasFlag(ModifierKeys.Control)) _selected.Clear();
            foreach (var a in _sheet.Art.Where(a => a.Layer.Movable && a.Layer.Index >= Math.Min(anchor,id) && a.Layer.Index <= Math.Max(anchor,id)))
                _selected.Add(a.Layer.Index);
        }
        else
        {
            if (modifiers.HasFlag(ModifierKeys.Control)) { if (!_selected.Remove(id)) _selected.Add(id); }
            else if (!_selected.Contains(id)) { _selected.Clear(); _selected.Add(id); }
            _anchor = id;
        }
        if (_selected.Contains(id)) _start = point;
        Refresh();
        return _start.HasValue;
    }

    private ModelPoint Clamp(double dx,double dy)
    {
        var box = ModelBounds.Empty;
        foreach (var a in _sheet.Art.Where(a => _selected.Contains(a.Layer.OwnerIndex)))
        {
            var p = _offsets.GetValueOrDefault(a.Layer.OwnerIndex);
            var b = a.Layer.Bounds.Offset(p.X,p.Y);
            var centered = new ModelBounds(-b.Width/2,-b.Height/2,b.Width,b.Height);
            box = box.Union(ModelMatrix.Rotation(-Angle(a.Layer.Index)*Math.PI/180).TransformBounds(centered).Offset(b.CenterX,b.CenterY));
        }
        return new(Math.Clamp(dx,Math.Min(0,-box.Left),Math.Max(0,_sheet.Width-box.Right)),
            Math.Clamp(dy,Math.Min(0,-box.Bottom),Math.Max(0,_sheet.Height-box.Top)));
    }
    private double Angle(int id) => _rotating == id ? _previewAngle : _offsets.GetValueOrDefault(id).Degrees;
    private double PointerAngle(Point point,int id)
    {
        var image = _images[id];
        return Math.Atan2(point.Y-Canvas.GetTop(image)-image.Height/2,point.X-Canvas.GetLeft(image)-image.Width/2)*180/Math.PI;
    }
    internal void Preview(Point point)
    {
        if (_start is not { } start) return;
        if (_rotating is int id)
        {
            _previewAngle = _offsets.GetValueOrDefault(id).Degrees + PointerAngle(point,id)-_startAngle;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) _previewAngle = Math.Round(_previewAngle/15)*15;
            _previewAngle = Math.IEEERemainder(_previewAngle,360);
            Refresh();
            return;
        }
        _drag = Clamp(point.X-start.X,start.Y-point.Y);
        Refresh();
    }
    internal void End(bool apply)
    {
        if (!_start.HasValue) return;
        _start=null;
        var rotating = _rotating;
        _rotating = null;
        var delta = _drag;
        _drag=default;
        if (Paper.IsMouseCaptured) Paper.ReleaseMouseCapture();
        if (apply && rotating is int id) SetAngle(id,_previewAngle);
        else if (apply) Commit(delta);
        Refresh();
    }
    private void SetAngle(int id,double degrees)
    {
        var previous = _offsets.GetValueOrDefault(id);
        var next = previous with { Degrees=Math.IEEERemainder(Math.Round(degrees,6),360) };
        if (next == previous) return;
        _undo.Push(new(_offsets)); _redo.Clear();
        if (next == default) _offsets.Remove(id); else _offsets[id]=next;
    }
    private void Commit(ModelPoint delta)
    {
        if (delta == default || _selected.Count == 0) return;
        _undo.Push(new(_offsets)); _redo.Clear();
        foreach (var id in _selected)
        {
            var p = _offsets.GetValueOrDefault(id).Offset(delta.X,delta.Y);
            if (p == default) _offsets.Remove(id); else _offsets[id]=p;
        }
    }
    private void Restore(Stack<Dictionary<int,CommentTransform>> from,Stack<Dictionary<int,CommentTransform>> to)
    {
        End(false);
        if (!from.TryPop(out var state)) return;
        to.Push(new(_offsets)); _offsets.Clear();
        foreach (var pair in state) _offsets.Add(pair.Key,pair.Value);
        Refresh();
    }
    private void Press(object sender,MouseButtonEventArgs e) { Paper.Focus(); if (Begin(e.GetPosition(Paper),Keyboard.Modifiers) && !Paper.CaptureMouse()) End(false); e.Handled=true; }
    private void Drag(object sender,MouseEventArgs e) => Preview(e.GetPosition(Paper));
    private void Release(object sender,MouseButtonEventArgs e) { Preview(e.GetPosition(Paper)); End(true); }
    private void LostCapture(object sender,MouseEventArgs e) => End(false);
    private void Undo(object sender,RoutedEventArgs e) { Restore(_undo,_redo); Paper.Focus(); }
    private void Redo(object sender,RoutedEventArgs e) { Restore(_redo,_undo); Paper.Focus(); }
    internal void Finish() { End(true); _completion.TrySetResult(new Dictionary<int,CommentTransform>(_offsets)); }
    private void Apply(object sender,RoutedEventArgs e) => Finish();
    private void Cancel(object sender,RoutedEventArgs e) { End(false); _completion.TrySetResult(null); }

    internal bool HandleKey(Key key,ModifierKeys mods)
    {
        if (key == Key.Escape) { if (_start.HasValue) End(false); else Cancel(this,new()); return true; }
        if (mods == ModifierKeys.Control)
        {
            switch (key)
            {
                case Key.A: End(false); _selected.UnionWith(_outlines.Keys); Refresh(); return true;
                case Key.Z: Restore(_undo,_redo); return true;
                case Key.Y: Restore(_redo,_undo); return true;
                case Key.S: SaveAfterApply=true; Apply(this,new()); return true;
            }
        }
        if (mods is not (ModifierKeys.None or ModifierKeys.Shift) || _start.HasValue || !Paper.IsKeyboardFocusWithin) return false;
        if (key == Key.R && _handle.IsVisible)
        {
            int id = _selected.Single();
            SetAngle(id,Angle(id)+(mods == ModifierKeys.Shift ? -15 : 15));
            Refresh(); return true;
        }
        double step=mods == ModifierKeys.Shift ? 10 : 1;
        double right = key == Key.Right ? step : key == Key.Left ? -step : 0;
        double down = key == Key.Down ? step : key == Key.Up ? -step : 0;
        if (right == 0 && down == 0) return false;
        var (x,y) = _sheet.Rotation switch { 90 => (down,right), 180 => (-right,down), 270 => (-down,-right), _ => (right,-down) };
        Commit(Clamp(x,y)); Refresh(); return true;
    }
}
