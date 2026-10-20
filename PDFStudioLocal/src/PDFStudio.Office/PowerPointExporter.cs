using System.Globalization;
using System.IO;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using D = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;

namespace PDFStudio.Office;

    /// <summary>Opcoes da exportacao para PowerPoint.</summary>
    public sealed record PowerPointExportOptions
    {
        /// <summary>Modo de exportacao. Padrao: <see cref="ExportMode.Editable"/>.</summary>
        public ExportMode Mode { get; init; } = ExportMode.Editable;

        /// <summary>Grava o relatorio de leitura ao lado do PPTX. Padrao: false.</summary>
        public bool WriteReport { get; init; }

        /// <summary>Instancia com os valores de padrao.</summary>
        public static PowerPointExportOptions Default { get; } = new();
    }

/// <summary>Resultado da exportacao.</summary>
public sealed record PowerPointExportResult(
    string Path,
    string? ReportPath,
    int SlideCount,
    int PageCount,
    IReadOnlyList<string> Warnings,
    int FidelityPageCount = 0)
{
    /// <summary>A exportacao gerou arquivo.</summary>
    public bool Success => Path is { Length: > 0 } && SlideCount > 0;
}

/// <summary>
/// Escreve um PPTX de verdade a partir do layout lido (S21): cada pagina vira um
/// slide, em dois modos.
/// </summary>
/// <remarks>
/// <para>
/// <b>Modo editavel.</b> Texto, imagem e tabela viram elementos independentes
/// posicionados conforme a geometria detectada — da para clicar, selecionar e
/// editar no PowerPoint. Nada de "pagina vira uma foto".
/// </para>
/// <para>
/// <b>Modo fidelidade.</b> A pagina renderizada entra como <i>fundo</i> do slide
/// (visualmente identica ao PDF), sem sobrepor uma segunda copia do texto.
/// Para editar os elementos individualmente, use o modo Editavel. Sem fonte de render (sem
/// <see cref="IPageImageSource"/>), o modo cai para o caminho de texto e o
/// relatorio registra o aviso — nao gera slide em branco.
/// </para>
/// <para>
/// <b>Proporcao do slide.</b> Pagina deitada (largura &gt; altura) =&gt; 16:9;
/// em pe =&gt; 4:3. O conteudo e escalado para caber, centralizado, preservando
/// a proporcao — assim o texto nao distorce.
/// </para>
/// <para>
/// <b>EMU.</b> 1 ponto = 12700 EMU (1/914400 de polegada x 72 pt/polegada).
/// </para>
/// </remarks>
public sealed class PowerPointExporter
{
    /// <summary>EMU por ponto (1 pt = 1/72 pol; 1 pol = 914400 EMU).</summary>
    private const long EmuPerPoint = 914400L / 72L;

    /// <summary>Slide 16:9 (13,333 x 7,5 pol), em EMU.</summary>
    private const long Slide16x9W = 12192000L;

    /// <summary>Slide 4:3 (10 x 7,5 pol), em EMU.</summary>
    private const long Slide4x3W = 9144000L;

    /// <summary>Altura de ambos os slides, em EMU.</summary>
    private const long SlideH = 6858000L;

    private readonly IPageImageSource? _pages;
    private uint _nextId = 2;

    /// <param name="pages">
    /// Fonte da imagem de pagina, para o modo Fidelidade. Nulo = nao ha como
    /// rasterizar; o modo Fidelidade degrada para texto e o relatorio avisa.
    /// </param>
    public PowerPointExporter(IPageImageSource? pages = null)
    {
        _pages = pages;
    }

    /// <summary>Grava o PPTX e devolve o resultado.</summary>
    public PowerPointExportResult Export(
        LayoutDocument document,
        string outputPath,
        PowerPointExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var settings = options ?? PowerPointExportOptions.Default;
        var warnings = document.Report.Warnings.ToList();
        var fidelityPages = 0;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        if (File.Exists(outputPath))
        {
            File.Delete(outputPath);
        }

        using (var doc = PresentationDocument.Create(outputPath, PresentationDocumentType.Presentation))
        {
            var presentationPart = doc.AddPresentationPart();
            presentationPart.Presentation = new P.Presentation();

            var slideMasterPart = presentationPart.AddNewPart<SlideMasterPart>();
            slideMasterPart.SlideMaster = BuildSlideMaster();

            var slideLayoutPart = slideMasterPart.AddNewPart<SlideLayoutPart>();
            slideLayoutPart.SlideLayout = BuildSlideLayout();
            // PowerPoint requires the layout -> master relationship as well as
            // master -> layout. Schema validation alone does not check this graph.
            slideLayoutPart.AddPart(slideMasterPart);
            var themePart = slideMasterPart.AddNewPart<ThemePart>();
            themePart.Theme = BuildTheme();
            presentationPart.AddPart(themePart);
            slideMasterPart.SlideMaster.InsertBefore(new P.SlideLayoutIdList(
                new P.SlideLayoutId
                {
                    Id = 2147483649U,
                    RelationshipId = slideMasterPart.GetIdOfPart(slideLayoutPart),
                }), slideMasterPart.SlideMaster.TextStyles);

            var slideIdList = new P.SlideIdList();
            uint slideId = 256;

            var (slideW, slideH) = SlideSize(document.Pages);

            for (var i = 0; i < document.Pages.Count; i++)
            {
                var page = document.Pages[i];
                var slidePart = presentationPart.AddNewPart<SlidePart>();
                slidePart.AddPart(slideLayoutPart);
                slidePart.Slide = BuildSlide(slidePart, page, slideW, slideH, settings, warnings);
                if (slidePart.Slide.CommonSlideData?.Background is not null) fidelityPages++;

                slideIdList.Append(new P.SlideId
                {
                    Id = slideId++,
                    RelationshipId = presentationPart.GetIdOfPart(slidePart),
                });
            }

            presentationPart.Presentation.Append(new P.SlideMasterIdList(
                new P.SlideMasterId
                {
                    Id = 2147483648U,
                    RelationshipId = presentationPart.GetIdOfPart(slideMasterPart),
                }));
            presentationPart.Presentation.Append(slideIdList);
            presentationPart.Presentation.Append(new P.SlideSize { Cx = (int)slideW, Cy = (int)slideH });
            presentationPart.Presentation.Append(new P.NotesSize { Cx = (int)Slide4x3W, Cy = (int)SlideH });

            presentationPart.Presentation.Save();
        }

        string? reportPath = null;
        if (settings.WriteReport)
        {
            reportPath = outputPath + ".relatorio.txt";
            File.WriteAllText(reportPath, document.Report.ToText());
        }

        return new PowerPointExportResult(
            outputPath, reportPath, document.Pages.Count, document.Pages.Count, warnings, fidelityPages);
    }

    // --- estrutura do pacote ------------------------------------------------

    private static D.Theme BuildTheme()
    {
        var colors = new D.ColorScheme(
            new D.Dark1Color(new D.RgbColorModelHex { Val = "000000" }),
            new D.Light1Color(new D.RgbColorModelHex { Val = "FFFFFF" }),
            new D.Dark2Color(new D.RgbColorModelHex { Val = "222222" }),
            new D.Light2Color(new D.RgbColorModelHex { Val = "EEEEEE" }),
            new D.Accent1Color(new D.RgbColorModelHex { Val = "4472C4" }),
            new D.Accent2Color(new D.RgbColorModelHex { Val = "ED7D31" }),
            new D.Accent3Color(new D.RgbColorModelHex { Val = "A5A5A5" }),
            new D.Accent4Color(new D.RgbColorModelHex { Val = "FFC000" }),
            new D.Accent5Color(new D.RgbColorModelHex { Val = "5B9BD5" }),
            new D.Accent6Color(new D.RgbColorModelHex { Val = "70AD47" }),
            new D.Hyperlink(new D.RgbColorModelHex { Val = "0563C1" }),
            new D.FollowedHyperlinkColor(new D.RgbColorModelHex { Val = "954F72" })) { Name = "PDF Studio" };
        var fonts = new D.FontScheme(
            new D.MajorFont(new D.LatinFont { Typeface = "Arial" },
                new D.EastAsianFont { Typeface = "" }, new D.ComplexScriptFont { Typeface = "" }),
            new D.MinorFont(new D.LatinFont { Typeface = "Arial" },
                new D.EastAsianFont { Typeface = "" }, new D.ComplexScriptFont { Typeface = "" })) { Name = "PDF Studio" };
        var fills = new D.FillStyleList();
        var lines = new D.LineStyleList();
        var effects = new D.EffectStyleList();
        var backgrounds = new D.BackgroundFillStyleList();
        for (var i = 0; i < 3; i++)
        {
            fills.Append(new D.SolidFill(new D.SchemeColor { Val = D.SchemeColorValues.PhColor }));
            lines.Append(new D.Outline(
                new D.SolidFill(new D.SchemeColor { Val = D.SchemeColorValues.PhColor }),
                new D.PresetDash { Val = D.PresetLineDashValues.Solid }) { Width = 12700 });
            effects.Append(new D.EffectStyle(new D.EffectList()));
            backgrounds.Append(new D.SolidFill(new D.SchemeColor { Val = D.SchemeColorValues.PhColor }));
        }
        return new D.Theme(new D.ThemeElements(colors, fonts,
            new D.FormatScheme(fills, lines, effects, backgrounds) { Name = "PDF Studio" })) { Name = "PDF Studio" };
    }

    private static P.SlideMaster BuildSlideMaster()
    {
        var colorMap = new P.ColorMap
        {
            Background1 = D.ColorSchemeIndexValues.Light1,
            Text1 = D.ColorSchemeIndexValues.Dark1,
            Background2 = D.ColorSchemeIndexValues.Light2,
            Text2 = D.ColorSchemeIndexValues.Dark2,
            Accent1 = D.ColorSchemeIndexValues.Accent1,
            Accent2 = D.ColorSchemeIndexValues.Accent2,
            Accent3 = D.ColorSchemeIndexValues.Accent3,
            Accent4 = D.ColorSchemeIndexValues.Accent4,
            Accent5 = D.ColorSchemeIndexValues.Accent5,
            Accent6 = D.ColorSchemeIndexValues.Accent6,
            Hyperlink = D.ColorSchemeIndexValues.Hyperlink,
            FollowedHyperlink = D.ColorSchemeIndexValues.FollowedHyperlink,
        };

        return new P.SlideMaster(
            new P.CommonSlideData(NewShapeTree()),
            colorMap,
            new P.TextStyles(
                new P.TitleStyle(new D.Level1ParagraphProperties()),
                new P.BodyStyle(new D.Level1ParagraphProperties()),
                new P.OtherStyle(new D.Level1ParagraphProperties())));
    }

    private static P.SlideLayout BuildSlideLayout() =>
        new(new P.CommonSlideData(NewShapeTree()),
             new P.ColorMapOverride(new D.MasterColorMapping()));

    private static P.ShapeTree NewShapeTree() =>
        new(
            new P.NonVisualGroupShapeProperties(
                new P.NonVisualDrawingProperties { Id = 1, Name = " " },
                new P.NonVisualGroupShapeDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.GroupShapeProperties(new D.TransformGroup()));

    // --- slide ------------------------------------------------------------

    private P.Slide BuildSlide(
        SlidePart slidePart, LayoutPage page, long slideW, long slideH,
        PowerPointExportOptions settings, List<string> warnings)
    {
        var spTree = NewShapeTree();
        var transform = PageTransform.For(page, slideW, slideH);

        LayoutPageImage? backdrop = null;
        var useFidelityBackdrop = settings.Mode == ExportMode.Fidelity &&
                                  _pages is not null &&
                                  _pages.TryGetPageImage(page.PageIndex, out backdrop) &&
                                  backdrop.Bytes.Length > 0;

        P.Background? background = null;
        if (useFidelityBackdrop)
        {
            var bgPart = slidePart.AddImagePart(ImagePartType.Png);
            using var stream = new MemoryStream(backdrop!.Bytes, writable: false);
            bgPart.FeedData(stream);
            var bgRel = slidePart.GetIdOfPart(bgPart);
            background = new P.Background(new P.BackgroundProperties(
                new D.BlipFill(
                    new D.Blip { Embed = bgRel },
                    new D.Stretch(new D.FillRectangle
                    {
                        Left = (int)Math.Round((slideW - page.WidthPt * transform.Scale) / (2 * slideW) * 100000),
                        Right = (int)Math.Round((slideW - page.WidthPt * transform.Scale) / (2 * slideW) * 100000),
                        Top = (int)Math.Round((slideH - page.HeightPt * transform.Scale) / (2 * slideH) * 100000),
                        Bottom = (int)Math.Round((slideH - page.HeightPt * transform.Scale) / (2 * slideH) * 100000),
                    })),
                new D.EffectList()));
        }
        else if (settings.Mode == ExportMode.Fidelity)
        {
            warnings.Add(
                $"pagina {page.PageIndex + 1}: modo Fidelidade pedido, mas nao ha imagem de " +
                "pagina (nenhuma fonte de render ligada); os elementos sairam como texto/figura.");
        }

        foreach (var block in page.Columns.SelectMany(c => c.Blocks))
        {
            AppendBlock(slidePart, spTree, block, transform, settings, useFidelityBackdrop);
        }

        var cSld = background is null
            ? new P.CommonSlideData(spTree)
            : new P.CommonSlideData(background, spTree);

        return new P.Slide(cSld);
    }

    private void AppendBlock(
        SlidePart slidePart, P.ShapeTree spTree, LayoutBlock block, PageTransform t,
        PowerPointExportOptions settings, bool fidelityBackdrop)
    {
        // O fundo ja contem texto, tabelas e imagens; duplicar objetos por cima
        // causa letras sobrepostas e deslocadas em leitores Office.
        if (fidelityBackdrop)
        {
            return;
        }

        switch (block.Kind)
        {
            case LayoutBlockKind.Image when block.Image is not null:
                AppendImage(slidePart, spTree, block, t);
                break;

            case LayoutBlockKind.Table when block.Table is not null:
                AppendTable(spTree, block, t);
                break;

            case LayoutBlockKind.Paragraph:
            case LayoutBlockKind.Heading:
            case LayoutBlockKind.Header:
            case LayoutBlockKind.Footer:
                if (block.Spans.Count > 0 && !string.IsNullOrEmpty(block.Text))
                {
                    AppendText(spTree, block, t, settings);
                }

                break;
        }
    }

    private void AppendText(
        P.ShapeTree spTree, LayoutBlock block, PageTransform t, PowerPointExportOptions settings)
    {
        var id = _nextId++;
        var (x, y, cx, cy) = t.Rect(block.Box);

        var paragraph = BuildParagraph(block.Spans, block.Alignment);

        var shape = new P.Shape(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = $"TextBox {id}" },
                new P.NonVisualShapeDrawingProperties { TextBox = true },
                new P.ApplicationNonVisualDrawingProperties()),
            new P.ShapeProperties(
                new D.Transform2D(
                    new D.Offset { X = x, Y = y },
                    new D.Extents { Cx = cx, Cy = cy }),
                new D.PresetGeometry(new D.AdjustValueList())
                {
                    Preset = D.ShapeTypeValues.Rectangle,
                }),
            new P.TextBody(
                new D.BodyProperties(),
                new D.ListStyle(),
                paragraph));

        spTree.Append(shape);
    }

    private void AppendImage(SlidePart slidePart, P.ShapeTree spTree, LayoutBlock block, PageTransform t)
    {
        var image = block.Image!;
        var partType = image.Extension.Equals("jpeg", StringComparison.OrdinalIgnoreCase) ||
                       image.Extension.Equals("jpg", StringComparison.OrdinalIgnoreCase)
            ? ImagePartType.Jpeg
            : ImagePartType.Png;

        var part = slidePart.AddImagePart(partType);
        using var stream = new MemoryStream(image.Bytes, writable: false);
        part.FeedData(stream);
        var relId = slidePart.GetIdOfPart(part);

        var id = _nextId++;
        var (x, y, cx, cy) = t.Rect(block.Box);

        var picture = new P.Picture(
            new P.NonVisualPictureProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = $"Picture {id}", Description = image.Source.Id },
                new P.NonVisualPictureDrawingProperties(new D.PictureLocks { NoChangeAspect = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.BlipFill(
                new D.Blip { Embed = relId },
                new D.Stretch(new D.FillRectangle())),
            new P.ShapeProperties(
                new D.Transform2D(
                    new D.Offset { X = x, Y = y },
                    new D.Extents { Cx = cx, Cy = cy }),
                new D.PresetGeometry(new D.AdjustValueList())
                {
                    Preset = D.ShapeTypeValues.Rectangle,
                }));

        spTree.Append(picture);
    }

    private void AppendTable(P.ShapeTree spTree, LayoutBlock block, PageTransform t)
    {
        var table = block.Table!;
        var columns = Math.Max(1, table.ColumnCount);
        var totalWidth = Math.Max(t.PageWidthPt, 1);
        var colW = (long)(totalWidth / columns * t.Scale);
        var rowH = (long)(18 * EmuPerPoint);

        var grid = new D.TableGrid();
        for (var c = 0; c < columns; c++)
        {
            grid.Append(new D.GridColumn { Width = colW });
        }

        var rows = new List<D.TableRow>();
        foreach (var row in table.Rows)
        {
            var tr = new D.TableRow { Height = rowH };
            for (var c = 0; c < columns; c++)
            {
                var cell = c < row.Cells.Count ? row.Cells[c] : null;
                var paragraph = cell is null
                    ? new D.Paragraph()
                    : BuildParagraph(cell.Spans, LayoutAlignment.Unknown);

                tr.Append(new D.TableCell(
                    new D.TextBody(new D.BodyProperties(), new D.ListStyle(), paragraph),
                    new D.TableCellProperties()));
            }

            rows.Add(tr);
        }

        var id = _nextId++;
        var (x, y, cx, cy) = t.Rect(block.Box);

        var dTable = new D.Table(
            new D.TableProperties { FirstRow = true, BandRow = true },
            grid);
        foreach (var tr in rows)
        {
            dTable.Append(tr);
        }

        var graphicFrame = new P.GraphicFrame(
            new P.NonVisualGraphicFrameProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = $"Table {id}" },
                new P.NonVisualGraphicFrameDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.Transform(
                new D.Offset { X = x, Y = y },
                new D.Extents { Cx = cx, Cy = cy }),
            new D.Graphic(
                new D.GraphicData(dTable)
                {
                    Uri = "http://schemas.openxmlformats.org/drawingml/2006/table",
                }));

        spTree.Append(graphicFrame);
    }

    private static D.Paragraph BuildParagraph(IReadOnlyList<LayoutSpan> spans, LayoutAlignment alignment)
    {
        var paragraph = new D.Paragraph();

        if (alignment is LayoutAlignment.Center or LayoutAlignment.Right)
        {
            paragraph.ParagraphProperties = new D.ParagraphProperties
            {
                Alignment = alignment == LayoutAlignment.Center
                    ? D.TextAlignmentTypeValues.Center
                    : D.TextAlignmentTypeValues.Right,
            };
        }

        foreach (var span in spans)
        {
            if (span.Text.Length == 0)
            {
                continue;
            }

            var style = span.Style;
            var rPr = new D.RunProperties { Language = "pt-BR" };

            if (style.Bold)
            {
                rPr.Bold = true;
            }

            if (style.Italic)
            {
                rPr.Italic = true;
            }

            rPr.FontSize = (int)Math.Round(style.FontSizePt * 100);

            rPr.Append(new D.SolidFill(new D.RgbColorModelHex
            {
                Val = $"{style.Color.R:X2}{style.Color.G:X2}{style.Color.B:X2}",
            }));

            if (style.FontFamily is { Length: > 0 } family)
            {
                rPr.Append(new D.LatinFont { Typeface = family });
            }

            paragraph.Append(new D.Run(rPr, new D.Text(span.Text)));
        }

        return paragraph;
    }

    // --- geometria ---------------------------------------------------------

    private static (long W, long H) SlideSize(IReadOnlyList<LayoutPage> pages)
    {
        var landscape = pages.Count == 0 || pages.All(p => p.WidthPt >= p.HeightPt);
        return landscape ? (Slide16x9W, SlideH) : (Slide4x3W, SlideH);
    }

    /// <summary>Mapeia a caixa da pagina (espaco exibido, Y para cima) para EMU no slide.</summary>
    private readonly record struct PageTransform(double PageWidthPt, double PageHeightPt, double Scale, long OffsetX, long OffsetY)
    {
        public (long X, long Y, long Cx, long Cy) Rect(ModelBounds box)
        {
            var x = OffsetX + (long)(box.Left * Scale);
            var y = OffsetY + (long)((PageHeightPt - (box.Bottom + box.Height)) * Scale);
            var cx = (long)(box.Width * Scale);
            var cy = (long)(box.Height * Scale);
            return (x, y, cx, cy);
        }

        public static PageTransform For(LayoutPage page, long slideW, long slideH)
        {
            var scale = Math.Min((double)slideW / page.WidthPt, (double)slideH / page.HeightPt);
            var offsetX = (slideW - page.WidthPt * scale) / 2.0;
            var offsetY = (slideH - page.HeightPt * scale) / 2.0;
            return new PageTransform(page.WidthPt, page.HeightPt, scale, (long)offsetX, (long)offsetY);
        }
    }
}
