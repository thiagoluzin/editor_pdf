using System.IO;
using System.Windows.Media.Imaging;
using PDFStudio.Core.Annotations;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App.ViewModels;

internal sealed record CommentArt(CommentLayer Layer,BitmapSource Image);
internal sealed record CommentSheet(double Width,double Height,int Page,int Rotation,BitmapSource Paper,IReadOnlyList<CommentArt> Art);

public sealed partial class MainViewModel
{
    internal async Task<PdfAnnotationItem?> RestyleCommentAsync(PdfAnnotationItem item, CommentAppearance change)
    {
        if (IsArchiveReadOnly || !CommentAppearance.Editable(item) || !PageAnnotations.Contains(item)) return null;
        PdfAnnotationItem? updated = null;
        await WithCurrentRevisionAsync("Aparência do comentário", async (source, viewer) =>
        {
            if (viewer.GetPageModel(item.PageIndex) is not { } original) return;
            var (page, _) = PageInCurrentRevision(original);
            int number = page.PageIndex + 1;
            bool duplicated = _pages!.Visible[page.PageIndex].DuplicateOf >= 0;
            if (!ConfirmarPerdaDeAssinatura()) return;
            string output = TemporaryEditPath();
            try
            {
                PdfAnnotationItem target;
                using (File.OpenRead(source))
                {
                    target = await Task.Run(() => Analysis.PdfCommentReader.LocateForStyle(source, number, original, item, duplicated));
                    await change.WriteAsync(source, output, target, page, default);
                }
                if (!await AdoptEditedRevisionAsync(viewer, output, "Alterar aparência do comentário")) return;
                _viewer?.GoToPage(number);
                updated = PageAnnotations.FirstOrDefault(a => a.PageNumber == number && a.AnnotationIndex == target.AnnotationIndex &&
                    a.Kind == target.Kind && a.SourceName == target.SourceName && a.Text == target.Text);
                if (CommentToolStyle.Supports(updated))
                {
                    var prior = CommentStyles.Get(updated!.Kind);
                    var actual = CommentToolStyle.From(updated);
                    CommentStyles.Set(updated.Kind, prior with { Color = change.Color ?? prior.Color, Opacity = change.Opacity ?? prior.Opacity,
                        SizePt = change.Width ?? change.FontSize ?? prior.SizePt,
                        InteriorColor = change.Fill == null ? prior.InteriorColor : actual.InteriorColor }, false);
                }
                StatusText = $"Aparência do comentário atualizada na página {number}.";
            }
            finally { DiscardRevision(output); }
        }, useViewerSnapshotWhenClean: true);
        return updated;
    }

    internal async Task<bool> MoveReviewCommentsAsync(Func<CommentSheet,Task<IReadOnlyDictionary<int,CommentTransform>?>> place)
    {
        bool completed = false;
        await WithCurrentRevisionAsync("Mover comentários", async (source, viewer) =>
        {
            if (IsArchiveReadOnly || viewer.GetPageModel(viewer.CurrentPage-1) is not { } original) return;
            using var sourceLock = File.OpenRead(source);
            var (page,_) = PageInCurrentRevision(original);
            int rotation = viewer.ViewRotation;
            var plan = await Task.Run(() => new CommentPlacement(source,page,default));
            if (!plan.Layers.Any(l => l.Movable)) { StatusText = "Esta página não tem comentários que possam ser movidos."; return; }
            var sheet = await Task.Run(() =>
            {
                string preview = TemporaryEditPath();
                try
                {
                    plan.WritePreview(preview,default);
                    using var document = _documentService.Open(preview);
                    var size = document.GetPageSize(0);
                    var area = plan.Layers.Sum(l => l.Bounds.Width*l.Bounds.Height);
                    var scale = Math.Min(3,Math.Min(1800/Math.Max(size.Width,size.Height),
                        Math.Sqrt(16000000 / (size.Width*size.Height*(1 + area/(page.WidthPt*page.HeightPt))))));
                    using var paper = document.RenderPage(0,scale);
                    var art = new List<CommentArt>();
                    foreach (var layer in plan.Layers)
                    {
                        using var image = document.RenderTransparentPage(art.Count+1,scale,default);
                        art.Add(new(layer,SkiaBitmapConverter.ToBitmapSource(image)));
                    }
                    return new CommentSheet(page.WidthPt,page.HeightPt,page.PageIndex+1,rotation,SkiaBitmapConverter.ToBitmapSource(paper),art);
                }
                finally { DiscardRevision(preview); }
            });
            var offsets = await place(sheet);
            if (offsets == null) return;
            if (offsets.All(p => p.Value == default)) { completed=true; return; }
            if (!ConfirmarPerdaDeAssinatura()) return;
            string output = TemporaryEditPath();
            try
            {
                await Task.Run(() => plan.Write(offsets,output,default));
                if (await AdoptEditedRevisionAsync(viewer,output,"Mover comentários"))
                {
                    _viewer?.GoToPage(page.PageIndex+1);
                    StatusText = $"Comentários reposicionados na página {page.PageIndex+1}.";
                    completed = true;
                }
            }
            finally { DiscardRevision(output); }
        });
        return completed;
    }
}
