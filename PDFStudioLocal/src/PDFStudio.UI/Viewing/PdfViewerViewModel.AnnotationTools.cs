using PDFStudio.DocumentModel;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Annotations;
using PDFStudio.Analysis;

namespace PDFStudio.UI.Viewing;

public sealed partial class PdfViewerViewModel
{
    public CommentToolPreferences CommentStyles { get; set; } = new([]);
    private (string Revision,int Page, IReadOnlyList<ModelQuad> Words)? _visibleMarkupWords;
    internal IReadOnlyList<ModelQuad> MarkableWords(PageModel model)
    {
        if(SourceSha256!=BaselineSha256)
        {
            if (_visibleMarkupWords is { } saved && saved.Page==model.PageIndex && saved.Revision==SourceSha256) return saved.Words;
            using var extractor=new PdfPigTextExtractor(SourcePath,RetainCurrentRevision());
            var visible=extractor.Extract(model.PageIndex);
            var geometry = visible.HasGeometry ? ExtractedTextGeometry(visible, 1) : GetGeometry(model.PageIndex);
            var words=visible.Words.Select(w=>WordQuad(w.Bounds,geometry,model.HeightPt,w.OrientedBounds)).ToArray();
            _visibleMarkupWords=(SourceSha256,model.PageIndex,words);
            return words;
        }
        var text=_textProvider?.GetPageText(model.PageIndex);
        if(text==null || text.Words.Count==0 || model.InsertedTextObjects.Count!=0 || model.TextObjects.Any(t=>t.IsDeleted || t.IsModified))
            return model.TextObjects.Concat(model.InsertedTextObjects).Where(t=>!t.IsDeleted && !t.IsInvisible && t.CurrentText.Length>0)
                .Select(t=>ModelQuad.FromBoundsTopLeft(t.BoundingBox)).ToArray();
        var pageGeometry=GetGeometry(model.PageIndex);
        return text.Words.Select(w=>WordQuad(w.Bounds,pageGeometry,model.HeightPt,w.OrientedBounds)).ToArray();
    }
    private static ModelQuad WordQuad(PdfRect b,PageGeometry geometry,double height,ModelQuad? oriented=null)
    {
        ModelPoint Map(double x,double y)
        {
            var p=geometry.ToPixels(x,y);
            return new(p.X/geometry.Scale,height-p.Y/geometry.Scale);
        }
        if(oriented is { } q) return new(Map(q.P0.X,q.P0.Y),Map(q.P1.X,q.P1.Y),Map(q.P2.X,q.P2.Y),Map(q.P3.X,q.P3.Y));
        return new(Map(b.X,b.Y+b.Height),Map(b.Right,b.Y+b.Height),Map(b.Right,b.Y),Map(b.X,b.Y));
    }
    public bool MarkSelectedWords(PdfAnnotationKind kind,string author)
    {
        if(!HasSelection || IsRestrictedReadOnly || Stack==null) return false;
        var regions=_allText!=null ? _allText.PageBounds.Select((boxes,page)=>(page,boxes)) :
            _selection!.Highlights.GroupBy(h=>h.Page).Select(g=>(g.Key,g.Select(h=>h.SourceBounds).ToArray()));
        var marks=new List<(PageModel,PdfAnnotationItem)>();
        foreach(var (index,boxes) in regions)
        {
            if(boxes.Length==0 || GetPageModel(index) is not { } model) continue;
            var geometry=GetGeometry(index);
            var oriented=_textProvider?.GetPageText(index).Words.Where(w=>w.OrientedBounds.HasValue).ToLookup(w=>w.Bounds,w=>w.OrientedBounds);
            var quads=boxes.Select(b=>WordQuad(b,geometry,model.HeightPt,oriented?[b].FirstOrDefault())).ToArray();
            var mark=PdfAnnotationEngine.CreateTextMarkup(kind,index,quads);
            CommentStyles.Apply(mark);
            mark.Author=author;
            marks.Add((model,mark));
        }
        if(marks.Count==0 || !AddAnnotationBatch(marks,marks[0].Item2.DisplayType)) return false;
        ClearSelection();
        return true;
    }
}
