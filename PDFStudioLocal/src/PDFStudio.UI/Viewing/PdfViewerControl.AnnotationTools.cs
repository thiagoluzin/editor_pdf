using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Globalization;
using PDFStudio.Core.Annotations;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    public static readonly DependencyProperty KeepCommentToolProperty=DependencyProperty.Register(nameof(KeepCommentTool),typeof(bool),typeof(PdfViewerControl));
    public bool KeepCommentTool { get=>(bool)GetValue(KeepCommentToolProperty); set=>SetValue(KeepCommentToolProperty,value); }
    public static readonly DependencyProperty AnnotationAuthorProperty=DependencyProperty.Register(nameof(AnnotationAuthor),typeof(string),typeof(PdfViewerControl),new PropertyMetadata(""));
    public string AnnotationAuthor { get=>(string)GetValue(AnnotationAuthorProperty); set=>SetValue(AnnotationAuthorProperty,value); }
    private PdfAnnotationKind? _armedComment;
    private Image? _commentImage;
    private sealed class Gesture(PdfPageViewModel surface,PageModel model,ModelPoint start,long version)
    {
        public PdfPageViewModel Surface { get; }=surface;
        public PageModel Model { get; }=model;
        public ModelPoint Start { get; }=start;
        public long Version { get; }=version;
        public List<ModelPoint> Ink { get; }=[start];
        public IReadOnlyList<ModelQuad> Words { get; set; }=[];
        public int FirstWord { get; set; }=-1;
        public double FreeTextHeight { get; set; }
        public PdfAnnotationItem? Item { get; set; }
    }
    private Gesture? _commentGesture;
    private readonly Dictionary<PdfAnnotationKind,string> _commentLabels=[];
    internal bool SelectPageComment(int pageIndex, Point point)
    {
        if (!AnnotationBar.IsVisible || _armedComment != null || CommentPropertiesRequested == null ||
            ViewModel is not { IsRestrictedReadOnly: false, IsEditMode: false, IsInsertMode: false, IsImageInsertMode: false } viewer ||
            viewer.CommentAt(pageIndex, point.X, point.Y, requireText: false) is not { } comment ||
            !CommentAppearance.Editable(comment)) return false;
        CommentPropertiesRequested(this, comment);
        return true;
    }
    public void OpenAnnotationTools(PdfAnnotationKind? tool=null)
    {
        if(ViewModel is not { IsRestrictedReadOnly:false, Stack:not null } viewer || !viewer.CommitPendingText()) return;
        viewer.ShowComments=true;
        AnnotationBar.Visibility=Visibility.Visible;
        if(tool.HasValue) AnnotationTool.SelectedValue=tool.ToString();
        if(_armedComment==null) AnnotationTool.Focus(); else PageList.Focus();
    }
    private void ChooseAnnotationTool(object sender,SelectionChangedEventArgs e)
    {
        if(AnnotationText==null) return;
        if(_armedComment is { } previous) _commentLabels[previous]=AnnotationText.Text;
        FinishPageComment(false);
        _armedComment=null;
        CommentStylePopup.IsOpen=false;
        StyleButton.IsEnabled=false;
        if(ViewModel is { IsRestrictedReadOnly:false,Stack:not null } viewer &&
            Enum.TryParse<PdfAnnotationKind>(AnnotationTool.SelectedValue as string,out var kind))
        {
            if(!viewer.CommitPendingText()) { AnnotationTool.SelectedIndex=0; return; }
            CancelAreaZoom(); CancelInkEraser();
            viewer.IsEditMode=viewer.IsInsertMode=viewer.IsImageInsertMode=viewer.UseHandTool=false;
            viewer.ShowComments=true;
            _armedComment=kind;
            StyleButton.IsEnabled=true;
            AnnotationText.Text=_commentLabels.GetValueOrDefault(kind,kind switch
            {
                PdfAnnotationKind.Stamp=>"APROVADO",PdfAnnotationKind.StickyNote=>"Comentário",_=>""
            });
            bool needsText=kind is PdfAnnotationKind.FreeText or PdfAnnotationKind.StickyNote or PdfAnnotationKind.Stamp;
            bool multiline=kind is PdfAnnotationKind.FreeText or PdfAnnotationKind.StickyNote;
            AnnotationText.AcceptsReturn=multiline;
            AnnotationText.TextWrapping=multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
            AnnotationText.MinLines=multiline ? 3 : 1;
            AnnotationText.MaxLines=multiline ? 6 : 1;
            AnnotationText.ToolTip=multiline
                ? "Digite a mensagem e clique ou arraste na página. Enter inicia outra linha. Ctrl+Enter volta à página."
                : "Digite o rótulo do carimbo e clique ou arraste na página.";
            AnnotationText.Visibility=needsText ? Visibility.Visible : Visibility.Collapsed;
            PageList.Cursor=kind==PdfAnnotationKind.FreehandInk ? Cursors.Pen : Cursors.Cross;
            PageList.ForceCursor=true;
            if(needsText) { AnnotationText.Focus(); AnnotationText.SelectAll(); }
            else PageList.Focus();
        }
        else
        {
            AnnotationText.Visibility=Visibility.Collapsed;
            PageList.ClearValue(CursorProperty); PageList.ClearValue(ForceCursorProperty);
        }
    }
    private void DismissAnnotationTools()
    {
        if(AnnotationBar==null || AnnotationBar.Visibility!=Visibility.Visible) return;
        FinishPageComment(false);
        AnnotationTool.SelectedIndex=0;
        AnnotationBar.Visibility=Visibility.Collapsed;
    }
    private void CloseAnnotationBar(object sender,RoutedEventArgs e) { DismissAnnotationTools(); PageList.Focus(); }
    private void OpenCommentStyle(object sender,RoutedEventArgs e)
    {
        if (_armedComment is not { } kind || ViewModel is not { } viewer) return;
        var style = viewer.CommentStyles.Get(kind);
        StyleColors.SelectedColor = style.Color;
        StyleHex.Text = style.Color.ToString();
        StyleOpacity.Text = (style.Opacity*100).ToString("0.###",CultureInfo.CurrentCulture);
        var size = style.SizePt ?? CommentToolStyle.Original(kind).SizePt;
        StyleSizeRow.Visibility = size.HasValue ? Visibility.Visible : Visibility.Collapsed;
        StyleSizeLabel.Content = kind is PdfAnnotationKind.FreehandInk or PdfAnnotationKind.Rectangle ? "Espessura (pt)" : "Tamanho do texto (pt)";
        StyleSize.Text = size?.ToString(CultureInfo.CurrentCulture) ?? "";
        StyleFillRow.Visibility = kind == PdfAnnotationKind.Rectangle ? Visibility.Visible : Visibility.Collapsed;
        StyleFill.Text = style.InteriorColor?.ToString() ?? "Sem cor";
        StyleError.Text = "";
        CommentStylePopup.IsOpen = true;
        StyleHex.Focus();
    }
    private void ApplyCommentStyle(object sender,RoutedEventArgs e)
    {
        if (_armedComment is not { } kind || ViewModel is not { } viewer) return;
        var rgb = PDFStudio.Core.Branding.CustomIconGenerator.ParseHexColor(StyleHex.Text);
        if (rgb is not { Alpha:255 } color) { StyleError.Text="Informe a cor no formato #RRGGBB."; return; }
        if (!double.TryParse(StyleOpacity.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out var percent) || percent is not (>=0 and <=100))
        { StyleError.Text="Informe uma opacidade de 0 a 100%."; return; }
        double? size = null;
        if (StyleSizeRow.Visibility == Visibility.Visible)
        {
            if (!double.TryParse(StyleSize.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out var pt) ||
                !double.IsFinite(pt) || pt < 0 || (kind is not (PdfAnnotationKind.FreehandInk or PdfAnnotationKind.Rectangle) && pt == 0))
            { StyleError.Text="Confira o tamanho em pontos."; return; }
            size = pt;
        }
        var style = viewer.CommentStyles.Get(kind) with { Color = new(255,color.Red,color.Green,color.Blue), Opacity = percent/100, SizePt = size };
        if (kind == PdfAnnotationKind.Rectangle)
        {
            if (StyleFill.Text.Trim().Equals("Sem cor", StringComparison.CurrentCultureIgnoreCase)) style = style with { InteriorColor = null };
            else if (PDFStudio.Core.Branding.CustomIconGenerator.ParseHexColor(StyleFill.Text) is { Alpha: 255 } fill)
                style = style with { InteriorColor = new(255, fill.Red, fill.Green, fill.Blue) };
            else { StyleError.Text = "Informe o preenchimento em #RRGGBB ou escolha Sem cor."; return; }
        }
        if (!viewer.CommentStyles.Set(kind,style,sender==RememberStyleButton))
        { StyleError.Text="Não foi possível guardar a aparência."; return; }
        CommentStylePopup.IsOpen=false;
        PageList.Focus();
    }
    private void CommentSwatchSelected(object? sender,EventArgs e) => StyleHex.Text = StyleColors.SelectedColor.ToString();
    private void RestoreCommentStyle(object sender,RoutedEventArgs e)
    {
        if (_armedComment is not { } kind || ViewModel is not { } viewer) return;
        if (!viewer.CommentStyles.Set(kind,null,true)) { StyleError.Text="Não foi possível restaurar a aparência."; return; }
        CommentStylePopup.IsOpen=false;
        PageList.Focus();
    }
    private void CommentStyleKey(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.Escape) { CommentStylePopup.IsOpen=false; StyleButton.Focus(); e.Handled=true; }
    }
    private void AnnotationBarKey(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.Escape && !AnnotationTool.IsDropDownOpen) { CloseAnnotationBar(sender,e); e.Handled=true; }
        else if (e.Key==Key.Enter && AnnotationText.IsKeyboardFocusWithin &&
                 (!AnnotationText.AcceptsReturn || Keyboard.Modifiers==ModifierKeys.Control))
        {
            PageList.Focus();
            e.Handled=true;
        }
    }

    internal bool BeginPageComment(Image image,Point position)
    {
        if(_armedComment is not { } kind || ViewModel is not { IsRestrictedReadOnly:false,Stack:{ } stack } viewer ||
            image.DataContext is not PdfPageViewModel surface || viewer.GetPageModel(surface.PageIndex) is not { } model) return false;
        if(kind==PdfAnnotationKind.FreeText && string.IsNullOrWhiteSpace(AnnotationText.Text)) { AnnotationText.Focus(); return false; }
        FinishPageComment(false);
        _commentImage=image;
        var start=CommentPoint(model,position,viewer.Zoom);
        var gesture=new Gesture(surface,model,start,stack.CurrentVersion);
        _commentGesture=gesture;
        if(kind==PdfAnnotationKind.FreeText)
        {
            var size=viewer.CommentStyles.Get(kind).SizePt ?? PdfAnnotationEngine.DefaultFreeTextSize;
            var layout=AnnotationDrawing.FreeTextLayout(AnnotationText.Text,size,
                Math.Min(160,model.WidthPt),System.Windows.Media.Brushes.Black);
            gesture.FreeTextHeight=Math.Max(44,Math.Ceiling(layout.Height)+4);
        }
        if(kind is PdfAnnotationKind.Highlight or PdfAnnotationKind.Underline or PdfAnnotationKind.StrikeOut)
        {
            gesture.Words=viewer.MarkableWords(model);
            for(int i=0;i<gesture.Words.Count;i++)
                if(gesture.Words[i].Contains(start.X,start.Y)) { gesture.FirstWord=i; break; }
        }
        PreviewPageComment(position);
        return true;
    }
    private static ModelPoint CommentPoint(PageModel model,Point local,double zoom) =>
        new(Math.Clamp(local.X/zoom,0,model.WidthPt),Math.Clamp(model.HeightPt-local.Y/zoom,0,model.HeightPt));
    private static int NearestWord(IReadOnlyList<ModelQuad> words,ModelPoint point)
    {
        int nearest=0; double distance=double.PositiveInfinity;
        for(int i=0;i<words.Count;i++)
        {
            var quad=words[i];
            if(quad.Contains(point.X,point.Y)) return i;
            var b=quad.Bounds;
            var dx=point.X-Math.Clamp(point.X,b.Left,b.Right); var dy=point.Y-Math.Clamp(point.Y,b.Bottom,b.Top);
            double d=dx*dx+dy*dy;
            if(d<distance) { distance=d; nearest=i; }
        }
        return nearest;
    }
    internal void PreviewPageComment(Point local)
    {
        if(_commentGesture is not { } g || _armedComment is not { } kind || ViewModel is not { } viewer) return;
        if(!ReferenceEquals(_commentImage?.DataContext,g.Surface)) { FinishPageComment(false); return; }
        var page=g.Model;
        var p=CommentPoint(page,local,viewer.Zoom);
        var box=ModelBounds.FromEdges(g.Start.X,g.Start.Y,p.X,p.Y);
        bool dragged=Math.Max(box.Width,box.Height)*viewer.Zoom>=3;
        int index=page.PageIndex;
        ModelBounds At(double width,double height)
        {
            width=Math.Min(width,page.WidthPt); height=Math.Min(height,page.HeightPt);
            return new(Math.Clamp(g.Start.X,0,page.WidthPt-width),Math.Clamp(g.Start.Y-height,0,page.HeightPt-height),width,height);
        }
        PdfAnnotationItem? item;
        if(kind is PdfAnnotationKind.Highlight or PdfAnnotationKind.Underline or PdfAnnotationKind.StrikeOut)
        {
            IReadOnlyList<ModelQuad> quads=[];
            if(g.FirstWord>=0)
            {
                int last=NearestWord(g.Words,p);
                quads=g.Words.Skip(Math.Min(g.FirstWord,last)).Take(Math.Abs(g.FirstWord-last)+1).ToArray();
                box=quads.Aggregate(ModelBounds.Empty,(acc,q)=>acc.Union(q.Bounds));
            }
            if(box.Width<.1 || box.Height<.1) item=null;
            else
            {
                item=PdfAnnotationEngine.CreateTextMarkup(kind,index,quads.Count>0 ? quads : [ModelQuad.FromBoundsTopLeft(box)]);
            }
        }
        else if(kind==PdfAnnotationKind.FreehandInk)
        {
            if(g.Ink[^1]!=p) g.Ink.Add(p);
            item=PdfAnnotationEngine.CreateInk(index,g.Ink);
        }
        else
        {
            box=kind switch { PdfAnnotationKind.StickyNote=>At(22,22),PdfAnnotationKind.Stamp when !dragged=>At(150,40),
                PdfAnnotationKind.FreeText when !dragged=>At(160,g.FreeTextHeight),_=>box };
            item=box.IsEmpty ? null : kind switch
            {
                PdfAnnotationKind.Rectangle=>PdfAnnotationEngine.CreateRectangle(index,box),
                PdfAnnotationKind.Stamp=>PdfAnnotationEngine.CreateStamp(index,box,AnnotationText.Text),
                PdfAnnotationKind.FreeText=>PdfAnnotationEngine.CreateFreeText(index,box,AnnotationText.Text),
                PdfAnnotationKind.StickyNote=>PdfAnnotationEngine.CreateStickyNote(index,box.Left,box.Bottom,AnnotationText.Text),
                _=>null
            };
            if(item!=null) item.Bounds=box;
        }
        if (item != null) viewer.CommentStyles.Apply(item);
        g.Item=item;
        g.Surface.CommentGestureArt=item==null ? null : AnnotationDrawing.Draw(page,item);
    }
    internal bool FinishPageComment(bool apply)
    {
        if(_commentGesture is not { } g) return false;
        _commentGesture=null; _commentImage=null;
        g.Surface.CommentGestureArt=null;
        if(Mouse.Captured==PageList) PageList.ReleaseMouseCapture();
        if(!apply || g.Item is not { } item || ViewModel is not { IsRestrictedReadOnly:false,Stack:{ } stack } viewer ||
            stack.CurrentVersion!=g.Version || !ReferenceEquals(viewer.GetPageModel(item.PageIndex),g.Model)) return false;
        item.Author=AnnotationAuthor;
        if(!viewer.AddAnnotationItem(item,item.DisplayType)) return false;
        if(!KeepCommentTool) AnnotationTool.SelectedIndex=0;
        PageList.Focus(); return true;
    }
}
