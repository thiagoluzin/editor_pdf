using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using PDFStudio.DocumentModel;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

using PDFStudio.Layout;

namespace PDFStudio.Office;

/// <summary>
/// Escreve o DOCX a partir do layout lido.
/// </summary>
/// <remarks>
/// <para>
/// <b>Um DOCX de verdade, nao uma imagem dentro do Word.</b> Cada paragrafo vira
/// <c>w:p</c> com <c>w:r</c>/<c>w:rPr</c> (fonte, corpo, negrito, italico, cor),
/// cada tabela vira <c>w:tbl</c> com <c>w:tc</c>, cada figura vira
/// <c>w:drawing</c> com <c>pic:pic</c>. O texto fica editavel no Word: da para
/// clicar, corrigir, reaplicar estilo.
/// </para>
/// <para>
/// <b>O tamanho da pagina e as margens vem do PDF.</b> Sem isso o documento
/// exportado sai em Letter enquanto o original era A4, e o usuario reclamaria
/// com razao — a pagina e a unica coisa do layout que o PDF diz com precisao
/// absoluta (<c>/MediaBox</c>).
/// </para>
/// <para>
/// <b>Quebra de pagina: <c>w:br w:type="page"</c> quando a geometria nao muda,
/// secao nova quando muda.</b> Paginas de tamanhos diferentes no mesmo documento
/// existem (um PDF montado, um anexo escaneado colado no fim). Uma secao por
/// pagina resolveria os dois casos, mas enche o DOCX de <c>sectPr</c> e faz o
/// Word mostrar "quebra de secao" em vez de "quebra de pagina" na regua. O
/// caminho comum (geometria constante) usa a quebra simples.
/// </para>
/// <para>
/// <b>Ponto e twip.</b> O DOCX mede em <b>twips</b> (1/20 de ponto) para
/// pagina/margem e em <b>meio-pontos</b> para corpo de fonte, e em <b>EMU</b>
/// (1/914400 de polegada) para imagem. Errar o fator de 20 nao da erro: o
/// documento abre com a pagina do tamanho errado.
/// </para>
/// </remarks>
public sealed class WordExporter
{
    /// <summary>Twips por ponto.</summary>
    private const double TwipsPerPoint = 20.0;

    /// <summary>EMU por ponto (1 pt = 1/72 pol; 1 pol = 914400 EMU).</summary>
    private const double EmuPerPoint = 914400.0 / 72.0;

    /// <summary>Margem usada quando a pagina nao da nenhuma pista (1 polegada).</summary>
    private const double DefaultMarginPt = 72.0;

    private readonly IPageImageSource? _pages;

    /// <summary>Proximo id de desenho. Ver <see cref="BuildImage"/>.</summary>
    private uint _nextDrawingId = 1;

    /// <param name="pages">
    /// Fonte das imagens de pagina, para o modo Fidelidade. Nulo significa "nao
    /// ha como rasterizar": as paginas de baixa confianca caem para texto e o
    /// relatorio registra o aviso.
    /// </param>
    public WordExporter(IPageImageSource? pages = null)
    {
        _pages = pages;
    }

    /// <summary>Grava o DOCX e devolve o relatorio.</summary>
    public WordExportResult Export(
        LayoutDocument document,
        string outputPath,
        WordExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var settings = options ?? WordExportOptions.Default;
        var warnings = document.Report.Warnings.ToList();
        var fidelity = new List<int>();

        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using (var package = WordprocessingDocument.Create(outputPath, WordprocessingDocumentType.Document))
        {
            var main = package.AddMainDocumentPart();
            main.Document = new Document();
            var body = new Body();
            main.Document.AppendChild(body);

            AddStyles(main);
            WritePages(main, body, document, settings, fidelity, warnings, cancellationToken);

            main.Document.Save();
        }

        var report = document.Report with
        {
            PagesInFidelityMode = fidelity.Count,
            Warnings = warnings,
        };

        string? reportPath = null;
        if (settings.WriteReport)
        {
            reportPath = outputPath + ".relatorio.txt";
            File.WriteAllText(reportPath, report.ToText());
        }

        return new WordExportResult(outputPath, reportPath, report);
    }

    private void WritePages(
        MainDocumentPart main,
        Body body,
        LayoutDocument document,
        WordExportOptions options,
        List<int> fidelity,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        SectionGeometry? current = null;

        for (var i = 0; i < document.Pages.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var page = document.Pages[i];
            var useImage = options.Mode == ExportMode.Fidelity && IsFidelityPage(document.Report, page.PageIndex);
            var geometry = useImage ? Geometry(page) with { MarginPt = 0 } : Geometry(page);

            if (current is not null)
            {
                if (geometry.Equals(current))
                {
                    // Mesma geometria: quebra de pagina simples.
                    body.AppendChild(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
                }
                else
                {
                    // Geometria diferente: a secao anterior termina aqui, com o
                    // cabecalho da pagina que ela continha.
                    body.AppendChild(new Paragraph(new ParagraphProperties(
                        BuildSection(current.Value, main, document, i - 1))));
                }
            }

            if (useImage)
            {
                if (TryWritePageImage(main, body, page, warnings))
                {
                    fidelity.Add(page.PageIndex);
                }
                else
                {
                    // Sem imagem, o caminho de texto e o unico que resta — e e
                    // melhor que uma pagina em branco no lugar do scan.
                    WritePageText(main, body, page);
                }
            }
            else
            {
                WritePageText(main, body, page);
            }

            current = geometry;
        }

        // A ultima secao: o `sectPr` do corpo.
        body.AppendChild(current is null
            ? new SectionProperties()
            : BuildSection(current.Value, main, document, document.Pages.Count - 1));
    }

    private void WritePageText(MainDocumentPart main, Body body, LayoutPage page)
    {
        foreach (var block in page.Columns.SelectMany(c => c.Blocks))
        {
            AppendBlock(main, body, block);
        }
    }

    private void AppendBlock(MainDocumentPart main, Body body, LayoutBlock block)
    {
        switch (block.Kind)
        {
            case LayoutBlockKind.Table:
                body.AppendChild(BuildTable(block.Table!));
                break;

            case LayoutBlockKind.Image:
                body.AppendChild(BuildImage(main, block.Image!));
                if (block.Caption is { Length: > 0 } caption)
                {
                    body.AppendChild(new Paragraph(
                        new ParagraphProperties(new ParagraphStyleId { Val = "Caption" }),
                        new Run(new Text(caption) { Space = SpaceProcessingModeValues.Preserve })));
                }

                break;

            case LayoutBlockKind.Heading:
                body.AppendChild(BuildTextParagraph(block, $"Heading{block.NestingLevel}"));
                break;

            default:
                body.AppendChild(BuildTextParagraph(block, null));
                break;
        }
    }

    private static Paragraph BuildTextParagraph(LayoutBlock block, string? styleId)
    {
        var properties = new ParagraphProperties();

        if (styleId is not null)
        {
            properties.AppendChild(new ParagraphStyleId { Val = styleId });
        }

        if (block.Alignment is LayoutAlignment.Center or LayoutAlignment.Right)
        {
            properties.AppendChild(new Justification
            {
                Val = block.Alignment == LayoutAlignment.Center
                    ? JustificationValues.Center
                    : JustificationValues.Right,
            });
        }

        var paragraph = new Paragraph(properties);

        foreach (var span in block.Spans)
        {
            if (span.Text.Length == 0)
            {
                continue;
            }

            paragraph.AppendChild(new Run(BuildRunProperties(span.Style), new Text(span.Text)
            {
                // Sem `xml:space="preserve"` o Word come o espaco das pontas, e
                // "palavra palavra" viraria "palavrapalavra" quando o trecho
                // seguinte comeca com espaco.
                Space = SpaceProcessingModeValues.Preserve,
            }));
        }

        return paragraph;
    }

    /// <summary>Propriedades de trecho, na ordem que o schema exige.</summary>
    /// <remarks>
    /// <b>A ordem dos filhos de <c>w:rPr</c> nao e livre.</b> O schema define uma
    /// sequencia (<c>rFonts, b, bCs, i, iCs, ..., color, ..., sz, szCs, ...</c>) e
    /// o SDK <b>nao reordena</b>: ele grava na ordem em que se chama
    /// <c>AppendChild</c>. Fora de ordem o arquivo fica invalido, o validador
    /// acusa <c>unexpected child element</c> e o Word oferece "reparar" ao abrir —
    /// exatamente o que a sessao proibe. Por isso <c>sz</c> vai por ultimo, e nao
    /// logo depois de <c>rFonts</c> como a leitura natural sugeriria.
    /// </remarks>
    private static RunProperties BuildRunProperties(LayoutTextStyle style)
    {
        var properties = new RunProperties();

        if (style.FontFamily is { Length: > 0 } family)
        {
            properties.AppendChild(new RunFonts
            {
                Ascii = family,
                HighAnsi = family,
                ComplexScript = family,
            });
        }

        if (style.Bold)
        {
            properties.AppendChild(new Bold());
        }

        if (style.Italic)
        {
            properties.AppendChild(new Italic());
        }

        properties.AppendChild(new Color
        {
            Val = $"{style.Color.R:X2}{style.Color.G:X2}{style.Color.B:X2}",
        });

        // Corpo vai em MEIO-PONTO: 12 pt = 24. E vai depois de `color`: o schema
        // poe `sz` no fim do grupo.
        properties.AppendChild(new FontSize
        {
            Val = Math.Round(style.FontSizePt * 2).ToString(CultureInfo.InvariantCulture),
        });

        return properties;
    }

    /// <summary>Bordas de grade, na ordem que o schema exige.</summary>
    /// <remarks>
    /// Mesma armadilha do <c>rPr</c>: <c>CT_TblBorders</c> e
    /// <c>top, left, bottom, right, insideH, insideV</c>. A leitura visual
    /// "cima, baixo, esquerda, direita" grava <c>bottom</c> antes de <c>left</c> e
    /// invalida o arquivo.
    /// </remarks>
    private static TableBorders GridBorders() => new(
        new TopBorder { Val = BorderValues.Single, Size = 4 },
        new LeftBorder { Val = BorderValues.Single, Size = 4 },
        new BottomBorder { Val = BorderValues.Single, Size = 4 },
        new RightBorder { Val = BorderValues.Single, Size = 4 },
        new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 },
        new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 });

    private static Table BuildTable(LayoutTable table)
    {
        var result = new Table(
            new TableProperties(
                new TableStyle { Val = "TableGrid" },
                new TableWidth { Width = "0", Type = TableWidthUnitValues.Auto },
                GridBorders()),
            new TableGrid(table.ColumnLefts.Select(_ => new GridColumn())));

        foreach (var row in table.Rows)
        {
            var tableRow = new TableRow();
            foreach (var cell in row.Cells)
            {
                var paragraph = new Paragraph();

                // A celula herda o estilo do primeiro trecho nao vazio; o corpo
                // do texto da celula e o que mantem a tabela legivel.
                foreach (var span in cell.Spans)
                {
                    if (span.Text.Length == 0)
                    {
                        continue;
                    }

                    paragraph.AppendChild(new Run(BuildRunProperties(span.Style), new Text(span.Text)
                    {
                        Space = SpaceProcessingModeValues.Preserve,
                    }));
                }

                tableRow.AppendChild(new TableCell(
                    new TableCellProperties(new TableCellWidth { Type = TableWidthUnitValues.Auto }),
                    paragraph));
            }

            result.AppendChild(tableRow);
        }

        return result;
    }

    /// <summary>Desenho em linha com a imagem embutida.</summary>
    /// <remarks>
    /// <b>O id do desenho tem que ser unico no documento.</b>
    /// <c>wp:docPr/@id</c> e <c>pic:cNvPr/@id</c> identificam a forma para o Word;
    /// repetir o mesmo id em duas figuras faz o Word reclamar ao abrir. Um
    /// contador de instancia resolve — e continuar deterministico, porque a
    /// ordem de escrita e a ordem dos blocos.
    /// </remarks>
    private Paragraph BuildImage(MainDocumentPart main, LayoutImage image)
    {
        var partType = image.Extension.Equals("jpeg", StringComparison.OrdinalIgnoreCase) ||
                       image.Extension.Equals("jpg", StringComparison.OrdinalIgnoreCase)
            ? ImagePartType.Jpeg
            : ImagePartType.Png;

        var part = main.AddImagePart(partType);
        using (var stream = new MemoryStream(image.Bytes, writable: false))
        {
            part.FeedData(stream);
        }

        var relationshipId = main.GetIdOfPart(part);
        var id = _nextDrawingId++;

        return new Paragraph(new Run(InlineDrawing(relationshipId, id, image.WidthPt, image.HeightPt, image.Source.Id)));
    }

    private bool TryWritePageImage(
        MainDocumentPart main,
        Body body,
        LayoutPage page,
        List<string> warnings)
    {
        if (_pages is null || !_pages.TryGetPageImage(page.PageIndex, out var image) || image.Bytes.Length == 0)
        {
            warnings.Add(
                $"pagina {page.PageIndex + 1}: modo Fidelidade pedido, mas nao ha imagem de pagina " +
                "(nenhuma fonte de render ligada); o texto foi exportado no lugar dela.");
            return false;
        }

        body.AppendChild(BuildImage(main, new LayoutImage(
            Placeholder(page.PageIndex),
            image.Bytes,
            "png",
            image.WidthPt,
            image.HeightPt)));

        return true;
    }

    /// <summary>Objeto de imagem so para dar nome ao desenho da pagina inteira.</summary>
    private static ImageObject Placeholder(int pageIndex) => new()
    {
        Id = $"p{pageIndex}/pagina",
        PageIndex = pageIndex,
    };

    private static Drawing InlineDrawing(string relationshipId, uint id, double widthPt, double heightPt, string name)
    {
        var cx = (long)Math.Round(Math.Max(widthPt, 1) * EmuPerPoint);
        var cy = (long)Math.Round(Math.Max(heightPt, 1) * EmuPerPoint);

        return new Drawing(
            new DW.Inline(
                new DW.Extent { Cx = cx, Cy = cy },
                new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
                new DW.DocProperties { Id = id, Name = name },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = id, Name = name },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relationshipId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0L, Y = 0L },
                                    new A.Extents { Cx = cx, Cy = cy }),
                                new A.PresetGeometry(new A.AdjustValueList())
                                {
                                    Preset = A.ShapeTypeValues.Rectangle,
                                })))
                    {
                        Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture",
                    }))
            {
                DistanceFromTop = 0U,
                DistanceFromBottom = 0U,
                DistanceFromLeft = 0U,
                DistanceFromRight = 0U,
            });
    }

    private static SectionProperties BuildSection(
        SectionGeometry geometry,
        MainDocumentPart? main,
        LayoutDocument? document,
        int pageIndex)
    {
        var margin = (long)Math.Round(geometry.MarginPt * TwipsPerPoint);

        var section = new SectionProperties(
            new PageSize
            {
                Width = (uint)Math.Round(geometry.WidthPt * TwipsPerPoint),
                Height = (uint)Math.Round(geometry.HeightPt * TwipsPerPoint),
            },
            new PageMargin
            {
                Top = (int)margin,
                Right = (uint)margin,
                Bottom = (int)margin,
                Left = (uint)margin,
                Header = (uint)Math.Round(margin / 2.0),
                Footer = (uint)Math.Round(margin / 2.0),
                Gutter = 0U,
            });

        if (main is not null && document is not null &&
            pageIndex >= 0 && pageIndex < document.Pages.Count)
        {
            AttachHeaderFooter(main, section, document.Pages[pageIndex]);
        }

        return section;
    }

    private static void AttachHeaderFooter(MainDocumentPart main, SectionProperties section, LayoutPage page)
    {
        if (page.Headers.Count > 0)
        {
            var part = main.AddNewPart<HeaderPart>();
            part.Header = new Header(page.Headers.Select(b => BuildTextParagraph(b, null)));
            section.PrependChild(new HeaderReference
            {
                Type = HeaderFooterValues.Default,
                Id = main.GetIdOfPart(part),
            });
        }

        if (page.Footers.Count > 0)
        {
            var part = main.AddNewPart<FooterPart>();
            part.Footer = new Footer(page.Footers.Select(b => BuildTextParagraph(b, null)));
            section.PrependChild(new FooterReference
            {
                Type = HeaderFooterValues.Default,
                Id = main.GetIdOfPart(part),
            });
        }
    }

    /// <summary>Geometria da pagina, deduzida das caixas dos blocos.</summary>
    /// <remarks>
    /// <b>A margem sai do conteudo, nao de um palpite.</b> O PDF nao declara
    /// margem: ele declara onde o texto esta. A margem esquerda e o menor x do
    /// conteudo; a superior, a distancia do topo ate o bloco mais alto. O piso de
    /// 1 polegada evita margem zero num documento cujo texto encosta na borda
    /// (o que no Word deixaria o texto fora da area imprimivel).
    /// </remarks>
    private static SectionGeometry Geometry(LayoutPage page)
    {
        var blocks = page.AllBlocks.ToList();
        var margin = DefaultMarginPt;

        if (blocks.Count > 0)
        {
            var left = blocks.Min(b => b.Box.Left);
            var top = page.HeightPt - blocks.Max(b => b.Box.Top);
            var right = page.WidthPt - blocks.Max(b => b.Box.Right);
            var bottom = blocks.Min(b => b.Box.Bottom);

            var measured = new[] { left, top, right, bottom }
                .Where(v => v > 0)
                .DefaultIfEmpty(DefaultMarginPt)
                .Min();

            margin = Math.Clamp(measured, 12, DefaultMarginPt);
        }

        return new SectionGeometry(page.WidthPt, page.HeightPt, margin);
    }

    /// <summary>
    /// A pagina esta na lista que o motor marcou como "nao exportavel como
    /// texto".
    /// </summary>
    /// <remarks>
    /// <b>Pergunta ao relatorio, nao a uma segunda regra.</b> O modo Fidelidade
    /// nao reclassifica nada: ele consome a lista que o motor produziu. Uma
    /// segunda avaliacao aqui divergiria da primeira no primeiro dia em que a
    /// regra mudasse.
    /// </remarks>
    private static bool IsFidelityPage(LayoutReport report, int pageIndex) =>
        report.FidelityPages.Contains(pageIndex);

    private static void AddStyles(MainDocumentPart main)
    {
        var part = main.AddNewPart<StyleDefinitionsPart>();
        var styles = new Styles();

        styles.AppendChild(new Style(
            new StyleName { Val = "Normal" },
            new PrimaryStyle())
        {
            Type = StyleValues.Paragraph,
            StyleId = "Normal",
            Default = true,
        });

        for (var level = 1; level <= 6; level++)
        {
            styles.AppendChild(new Style(
                new StyleName { Val = $"heading {level}" },
                new BasedOn { Val = "Normal" },
                new NextParagraphStyle { Val = "Normal" },
                new StyleParagraphProperties(new KeepNext(), new SpacingBetweenLines { Before = "240", After = "120" }),
                new StyleRunProperties(new Bold(), new FontSize
                {
                    Val = Math.Round((24 - (level * 2)) * 2.0).ToString(CultureInfo.InvariantCulture),
                }))
            {
                Type = StyleValues.Paragraph,
                StyleId = $"Heading{level}",
            });
        }

        styles.AppendChild(new Style(
            new StyleName { Val = "caption" },
            new BasedOn { Val = "Normal" },
            new StyleRunProperties(new Italic(), new FontSize { Val = "20" }))
        {
            Type = StyleValues.Paragraph,
            StyleId = "Caption",
        });

        styles.AppendChild(new Style(
            new StyleName { Val = "Table Grid" },
            new StyleTableProperties(GridBorders()))
        {
            Type = StyleValues.Table,
            StyleId = "TableGrid",
        });

        part.Styles = styles;
    }

    /// <summary>Geometria de uma secao: tamanho da pagina e margem, em pontos.</summary>
    private readonly record struct SectionGeometry(double WidthPt, double HeightPt, double MarginPt);
}
