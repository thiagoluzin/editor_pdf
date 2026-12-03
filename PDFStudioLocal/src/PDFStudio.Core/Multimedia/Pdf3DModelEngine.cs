using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using PDFStudio.Security;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using static PDFStudio.Core.Pdf.PdfTokenNavigator;

namespace PDFStudio.Core.Multimedia;

public sealed record Pdf3DViewInfo(
    string ExternalName,
    string InternalName,
    string RenderMode,
    double YawDegrees,
    double PitchDegrees,
    double Zoom);

public sealed record Pdf3DNode(
    string Id,
    string Name,
    string Kind,
    bool IsVisible,
    IReadOnlyList<Pdf3DNode> Children);

public sealed record Pdf3DAnnotationInfo(
    int ObjectNumber,
    int PageNumber,
    string Title,
    string Format,
    int StreamLength,
    string DefaultViewName,
    IReadOnlyList<Pdf3DViewInfo> Views,
    Pdf3DNode ModelTreeRoot,
    ModelBounds Rect);

public sealed record Pdf3DRenderState(
    string RenderMode = "SolidWireframe",
    double YawDegrees = 35,
    double PitchDegrees = 25,
    double Zoom = 1.0,
    ISet<string>? HiddenNodeIds = null,
    string? ActiveViewName = null);

/// <summary>
/// Incorpora modelos 3D (U3D / PRC), inspeciona árvores de modelo (/VA /3DD),
/// aplica modos de renderização / visibilidade de nós e gera prévias 3D em SkiaSharp.
/// </summary>
public static class Pdf3DModelEngine
{
    public static byte[] CreateMinimalU3DModel(
        string modelName = "Modelo3D",
        IReadOnlyList<string>? partNames = null)
    {
        var parts = partNames is { Count: > 0 }
            ? partNames
            : ["CuboPrincipal", "SuporteBase", "ArestasReferencia"];

        // Constrói um arquivo ECMA-363 U3D mínimo válido (Header Block 0x00443355 = "U3D\0")
        // seguido por metadados estruturados de nós para reconstrução determinística da árvore.
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        // File Header Block: BlockType = 0x00443355 ('U','3','D','\0')
        bw.Write(Encoding.ASCII.GetBytes("U3D\0"));
        bw.Write((uint)32); // DataSize = header payload size (placeholder / 24 + meta)
        bw.Write((uint)0);  // MetaDataSize = 0
        bw.Write((uint)0x00000100); // MajorVersion 0, MinorVersion 1
        bw.Write((uint)0);  // ProfileIdentifier (Base)
        bw.Write((uint)24); // DeclarationSize
        bw.Write((ulong)128); // FileSize placeholder
        bw.Write((uint)0);  // CharacterEncoding = UTF-8
        bw.Write(1.0);      // UnitScalingFactor (meters)

        // Bloco de declaração de cena / nós (BlockType 0xFFFFFF12)
        bw.Write(0xFFFFFF12u);
        var manifest = $"{modelName}|{string.Join(';', parts)}";
        var manifestBytes = Encoding.UTF8.GetBytes(manifest);
        bw.Write((uint)manifestBytes.Length);
        bw.Write((uint)0);
        bw.Write(manifestBytes);
        while ((ms.Length & 3) != 0)
            bw.Write((byte)0);

        bw.Flush();
        var bytes = ms.ToArray();
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(24, 8), (ulong)bytes.Length);
        return bytes;
    }

    public static (string Format, string ModelTitle, Pdf3DNode RootNode) Parse3DStream(
        byte[] streamBytes,
        string fallbackTitle = "Modelo 3D")
    {
        ArgumentNullException.ThrowIfNull(streamBytes);
        string format = Detect3DFormat(streamBytes);

        var partNames = new List<string>();
        string title = string.IsNullOrWhiteSpace(fallbackTitle) ? "Modelo 3D" : fallbackTitle;

        if (format == "U3D" && streamBytes.Length > 56)
        {
            uint blockType = BinaryPrimitives.ReadUInt32LittleEndian(streamBytes.AsSpan(44, 4));
            if (blockType == 0xFFFFFF12u && streamBytes.Length >= 56)
            {
                int dataSize = BinaryPrimitives.ReadInt32LittleEndian(streamBytes.AsSpan(48, 4));
                if (dataSize > 0 && 56 + dataSize <= streamBytes.Length)
                {
                    var manifest = Encoding.UTF8.GetString(streamBytes, 56, dataSize);
                    var split = manifest.Split('|', 2);
                    if (!string.IsNullOrWhiteSpace(split[0])) title = split[0].Trim();
                    if (split.Length > 1)
                    {
                        foreach (var p in split[1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            partNames.Add(p);
                    }
                }
            }
        }
        else if (format == "PRC")
        {
            var ascii = Encoding.Latin1.GetString(streamBytes);
            int idx = ascii.IndexOf("PARTS:", StringComparison.Ordinal);
            if (idx >= 0)
            {
                int end = ascii.IndexOf('\n', idx);
                var list = (end > idx ? ascii[(idx + 6)..end] : ascii[(idx + 6)..])
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                partNames.AddRange(list);
            }
        }

        if (partNames.Count == 0)
            partNames.AddRange(["MalhaPrincipal", "Subconjunto_01"]);

        var meshNodes = partNames
            .Select((name, idx) => new Pdf3DNode($"mesh:{idx}", name, "Mesh", true, []))
            .ToList();

        var sceneChildren = new List<Pdf3DNode>(meshNodes)
        {
            new("camera:default", "Câmera Padrão", "Camera", true, []),
            new("light:cad", "Iluminação CAD", "Light", true, [])
        };

        var root = new Pdf3DNode("root:scene", title, "Group", true, sceneChildren);
        return (format, title, root);
    }

    public static int Add3DAnnotation(
        string sourcePdf,
        string destinationPdf,
        int pageNumber,
        byte[] modelBytes,
        string title = "Modelo 3D",
        string contents = "Cena 3D interativa (U3D/PRC)",
        ModelBounds? bounds = null)
    {
        ArgumentNullException.ThrowIfNull(modelBytes);
        string format = Detect3DFormat(modelBytes);
        if (format == "Unknown")
            throw new InvalidDataException("Formato 3D não reconhecido. Envie um stream U3D ('U3D\\0') ou PRC ('PRC') válido.");

        var (_, parsedTitle, tree) = Parse3DStream(modelBytes, title);
        var effectiveTitle = string.IsNullOrWhiteSpace(title) ? parsedTitle : title.Trim();
        var box = bounds ?? ModelBounds.FromEdges(72, 120, 440, 420);
        int annotObj = 0;

        PdfMultimediaAndSoundEngine.AppendPageAnnotation(sourcePdf, destinationPdf, pageNumber, (pageObj, nextStart) =>
        {
            int next = nextStart;
            int v1Obj = next++;
            int v2Obj = next++;
            int v3Obj = next++;
            int s3dObj = next++;

            var v1Dict = "<< /Type /3DView /XN (Isometric) /IN (Isometric) /MS /M /CO 12 /C2W [0.819 -0.573 0 0.242 0.346 0.906 -0.519 -0.742 0.422 8 8 6] /RM << /Subtype /SolidWireframe >> >>";
            var v2Dict = "<< /Type /3DView /XN (Frontal) /IN (Front) /MS /M /CO 12 /C2W [1 0 0 0 0 1 0 -1 0 0 12 0] /RM << /Subtype /Solid >> >>";
            var v3Dict = "<< /Type /3DView /XN (Superior) /IN (Top) /MS /M /CO 12 /C2W [1 0 0 0 1 0 0 0 1 0 0 12] /RM << /Subtype /Wireframe >> >>";
            var s3dDict = string.Create(
                CultureInfo.InvariantCulture,
                $"<< /Type /3D /Subtype /{format} /VA [{v1Obj} 0 R {v2Obj} 0 R {v3Obj} 0 R] /DV 0 /Length {modelBytes.Length} >>");

            var tmpInfo = new Pdf3DAnnotationInfo(
                0,
                pageNumber,
                effectiveTitle,
                format,
                modelBytes.Length,
                "Isometric",
                [
                    new Pdf3DViewInfo("Isometric", "Isometric", "SolidWireframe", 35, 25, 1.0),
                    new Pdf3DViewInfo("Frontal", "Front", "Solid", 0, 0, 1.0),
                    new Pdf3DViewInfo("Superior", "Top", "Wireframe", 0, 88, 1.0)
                ],
                tree,
                box);
            var posterBytes = Render3DPreviewPngBytes(tmpInfo, new Pdf3DRenderState(), 420, 300);
            var (posterFormObj, posterObjs) = PdfMultimediaAndSoundEngine.BuildPosterFormXObject(ref next, box, posterBytes);

            annotObj = next++;
            var annotDict = string.Create(
                CultureInfo.InvariantCulture,
                $"<< /Type /Annot /Subtype /3D /Rect [{box.Left:0.###} {box.Bottom:0.###} {box.Right:0.###} {box.Top:0.###}] /P {pageObj} 0 R /F 4 /T {PdfDictionaryText.TextString(effectiveTitle)} /Subj (Modelo 3D) /Contents {PdfDictionaryText.TextString(contents)} /3DD {s3dObj} 0 R /3DV {v1Obj} 0 R /3DA << /A /PO /D /PC /AIS /I >> /AP << /N {posterFormObj} 0 R >> >>");

            var objs = new List<(int, byte[])>(posterObjs.Count + 5)
            {
                (v1Obj, PdfMultimediaAndSoundEngine.ObjBytes(v1Obj, v1Dict)),
                (v2Obj, PdfMultimediaAndSoundEngine.ObjBytes(v2Obj, v2Dict)),
                (v3Obj, PdfMultimediaAndSoundEngine.ObjBytes(v3Obj, v3Dict)),
                (s3dObj, PdfAEngine.BuildStreamObjBytes(s3dObj, s3dDict, modelBytes))
            };
            objs.AddRange(posterObjs);
            objs.Add((annotObj, PdfMultimediaAndSoundEngine.ObjBytes(annotObj, annotDict)));
            return (annotObj, objs);
        });

        return annotObj;
    }

    public static IReadOnlyList<Pdf3DAnnotationInfo> Inspect3DAnnotations(string pdfPath, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        var result = new List<Pdf3DAnnotationInfo>();
        using var pdf = PdfDocument.Open(full, PdfReadOptions.Create());

        for (int p = 1; p <= pdf.NumberOfPages; p++)
        {
            ct.ThrowIfCancellationRequested();
            var pageDict = FindPage(pdf, p - 1, ct);
            var annots = pageDict is not null ? GetArray(pdf, pageDict, "Annots") : [];
            if (annots.Count == 0) continue;

            for (int i = 0; i < annots.Count; i++)
            {
                var token = annots[i];
                int objNum = token is IndirectReferenceToken ir ? (int)ir.Data.ObjectNumber : -(p * 1000 + i);
                var annot = ResolveDictionary(pdf, token);
                if (annot is null || GetName(annot, "Subtype") != "3D")
                    continue;

                var title = ArticleThreadLinks.TextString(pdf, Get(annot, "T"))
                    ?? ArticleThreadLinks.TextString(pdf, Get(annot, "NM"))
                    ?? $"Modelo 3D #{objNum}";

                var s3d = GetStream(pdf, annot, "3DD");
                if (s3d is null) continue;
                if (!PdfStreamDecoder.TryDecode(pdf, s3d, out var bytes3d, out _))
                    bytes3d = s3d.Data.ToArray();

                var (format, _, sceneRoot) = Parse3DStream(bytes3d, title);

                var views = new List<Pdf3DViewInfo>();
                var va = GetArray(pdf, s3d.StreamDictionary, "VA");
                foreach (var vToken in va)
                {
                        var vDict = ResolveDictionary(pdf, vToken);
                        if (vDict is null) continue;
                        var xn = ArticleThreadLinks.TextString(pdf, Get(vDict, "XN")) ?? "Vista";
                        var inn = ArticleThreadLinks.TextString(pdf, Get(vDict, "IN")) ?? xn;
                        var rm = GetDictionary(pdf, vDict, "RM");
                        var rmSub = rm is not null ? GetName(rm, "Subtype") ?? "SolidWireframe" : "SolidWireframe";
                        var (yaw, pitch) = PresetAnglesForView(inn);
                        views.Add(new Pdf3DViewInfo(xn, inn, rmSub, yaw, pitch, 1.0));
                }

                string defaultView = views.Count > 0 ? views[0].ExternalName : "Isometric";
                var v3dv = GetDictionary(pdf, annot, "3DV");
                if (v3dv is not null)
                    defaultView = ArticleThreadLinks.TextString(pdf, Get(v3dv, "XN")) ?? defaultView;

                var viewNodes = views
                    .Select((v, idx) => new Pdf3DNode($"view:{idx}", v.ExternalName, "View", true, []))
                    .ToList();

                var fullTree = new Pdf3DNode(
                    $"annot:{objNum}",
                    $"{title} ({format})",
                    "Model3D",
                    true,
                    [
                        new Pdf3DNode("group:views", "Vistas 3D", "ViewGroup", true, viewNodes),
                        sceneRoot
                    ]);

                result.Add(new Pdf3DAnnotationInfo(
                    objNum,
                    p,
                    title,
                    format,
                    bytes3d.Length,
                    defaultView,
                    views,
                    fullTree,
                    ReadRect(pdf, annot)));
            }
        }

        return result;
    }

    public static string Render3DPreviewPng(
        Pdf3DAnnotationInfo model,
        Pdf3DRenderState state,
        string outputPngPath,
        int width = 560,
        int height = 380)
    {
        var bytes = Render3DPreviewPngBytes(model, state, width, height);
        var fullOut = Path.GetFullPath(outputPngPath);
        var dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(fullOut, bytes);
        return fullOut;
    }

    public static byte[] Render3DPreviewPngBytes(
        Pdf3DAnnotationInfo model,
        Pdf3DRenderState state,
        int width = 560,
        int height = 380)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(state);

        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(17, 24, 39));

        // Grade do piso CAD
        using var gridPaint = new SKPaint { Color = new SKColor(51, 65, 85), StrokeWidth = 1, IsAntialias = true };
        double yawRad = state.YawDegrees * Math.PI / 180.0;
        double pitchRad = state.PitchDegrees * Math.PI / 180.0;
        float zoom = (float)Math.Clamp(state.Zoom, 0.25, 4.0);
        float scale = Math.Min(width, height) * 0.24f * zoom;
        float cx = width * 0.52f;
        float cy = height * 0.55f;

        SKPoint Project(float x, float y, float z)
        {
            double x1 = x * Math.Cos(yawRad) - z * Math.Sin(yawRad);
            double z1 = x * Math.Sin(yawRad) + z * Math.Cos(yawRad);
            double y2 = y * Math.Cos(pitchRad) - z1 * Math.Sin(pitchRad);
            double z2 = y * Math.Sin(pitchRad) + z1 * Math.Cos(pitchRad);
            double persp = 4.2 / Math.Max(1.2, 4.2 + z2 * 0.35);
            return new SKPoint(
                cx + (float)(x1 * persp * scale),
                cy - (float)(y2 * persp * scale));
        }

        for (int g = -3; g <= 3; g++)
        {
            float p = g * 0.45f;
            canvas.DrawLine(Project(-1.35f, -0.7f, p), Project(1.35f, -0.7f, p), gridPaint);
            canvas.DrawLine(Project(p, -0.7f, -1.35f), Project(p, -0.7f, 1.35f), gridPaint);
        }

        var hidden = state.HiddenNodeIds ?? new HashSet<string>(StringComparer.Ordinal);
        var meshNodes = CollectMeshNodes(model.ModelTreeRoot);

        bool drawPrimary = meshNodes.Count == 0 || !hidden.Contains(meshNodes[0].Id);
        bool drawBase = meshNodes.Count < 2 || !hidden.Contains(meshNodes[1].Id);
        bool drawEdges = (meshNodes.Count < 3 || !hidden.Contains(meshNodes[2].Id)) &&
            state.RenderMode is "SolidWireframe" or "Wireframe" or "Transparent";
        bool fillSolid = state.RenderMode is "SolidWireframe" or "Solid" or "Transparent";
        byte alpha = state.RenderMode == "Transparent" ? (byte)115 : (byte)235;

        if (drawBase)
            DrawBox(canvas, Project, -1.1f, -0.7f, -0.8f, 1.1f, -0.42f, 0.8f, new SKColor(59, 130, 246, alpha), fillSolid, drawEdges);

        if (drawPrimary)
            DrawBox(canvas, Project, -0.6f, -0.42f, -0.55f, 0.6f, 0.72f, 0.55f, new SKColor(16, 185, 129, alpha), fillSolid, drawEdges);

        // Eixos XYZ no canto inferior esquerdo
        var origin = new SKPoint(52, height - 46);
        DrawAxis(canvas, origin, new SKPoint(origin.X + 28, origin.Y + 6), new SKColor(239, 68, 68), "X");
        DrawAxis(canvas, origin, new SKPoint(origin.X, origin.Y - 30), new SKColor(34, 197, 94), "Y");
        DrawAxis(canvas, origin, new SKPoint(origin.X - 22, origin.Y + 12), new SKColor(59, 130, 246), "Z");

        // Cabeçalho HUD
        using var font = new SKFont { Size = 13 };
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var muted = new SKPaint { Color = new SKColor(148, 163, 184), IsAntialias = true };
        int visibleCount = meshNodes.Count(n => !hidden.Contains(n.Id));
        canvas.DrawText($"{model.Title} [{model.Format}] — {state.RenderMode}", 18, 28, SKTextAlign.Left, font, white);
        canvas.DrawText(
            string.Create(CultureInfo.InvariantCulture, $"Vista: {state.ActiveViewName ?? model.DefaultViewName} | Yaw {state.YawDegrees:0}° Pitch {state.PitchDegrees:0}° | Nós visíveis: {visibleCount}/{Math.Max(1, meshNodes.Count)}"),
            18,
            48,
            SKTextAlign.Left,
            font,
            muted);

        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static string Detect3DFormat(byte[] bytes)
    {
        if (bytes.Length >= 4 && bytes[0] == 'U' && bytes[1] == '3' && bytes[2] == 'D' && bytes[3] == 0)
            return "U3D";
        if (bytes.Length >= 3 && bytes[0] == 'P' && bytes[1] == 'R' && bytes[2] == 'C')
            return "PRC";
        return "Unknown";
    }

    private static (double Yaw, double Pitch) PresetAnglesForView(string internalName) =>
        internalName.ToLowerInvariant() switch
        {
            "front" => (0, 0),
            "top" => (0, 88),
            "side" or "right" => (90, 0),
            _ => (35, 25)
        };

    private static List<Pdf3DNode> CollectMeshNodes(Pdf3DNode node)
    {
        var list = new List<Pdf3DNode>();
        if (node.Kind == "Mesh") list.Add(node);
        foreach (var child in node.Children)
            list.AddRange(CollectMeshNodes(child));
        return list;
    }

    private static void DrawBox(
        SKCanvas canvas,
        Func<float, float, float, SKPoint> project,
        float minX, float minY, float minZ,
        float maxX, float maxY, float maxZ,
        SKColor baseColor,
        bool fillSolid,
        bool drawEdges)
    {
        var corners = new[]
        {
            project(minX, minY, minZ), // 0
            project(maxX, minY, minZ), // 1
            project(maxX, maxY, minZ), // 2
            project(minX, maxY, minZ), // 3
            project(minX, minY, maxZ), // 4
            project(maxX, minY, maxZ), // 5
            project(maxX, maxY, maxZ), // 6
            project(minX, maxY, maxZ)  // 7
        };

        int[][] faces =
        [
            [0, 1, 2, 3],
            [4, 5, 6, 7],
            [0, 1, 5, 4],
            [2, 3, 7, 6],
            [1, 2, 6, 5],
            [0, 3, 7, 4]
        ];

        byte[] shade = [200, 235, 165, 255, 215, 185];
        using var stroke = new SKPaint { Color = new SKColor(226, 232, 240), Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, IsAntialias = true };

        for (int f = 0; f < faces.Length; f++)
        {
            using var builder = new SKPathBuilder();
            var face = faces[f];
            builder.MoveTo(corners[face[0]]);
            builder.LineTo(corners[face[1]]);
            builder.LineTo(corners[face[2]]);
            builder.LineTo(corners[face[3]]);
            builder.Close();
            using var path = builder.Detach();

            if (fillSolid)
            {
                float k = shade[f] / 255f;
                var shaded = new SKColor(
                    (byte)Math.Clamp(baseColor.Red * k, 0, 255),
                    (byte)Math.Clamp(baseColor.Green * k, 0, 255),
                    (byte)Math.Clamp(baseColor.Blue * k, 0, 255),
                    baseColor.Alpha);
                using var fill = new SKPaint { Color = shaded, Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawPath(path, fill);
            }

            if (drawEdges || !fillSolid)
                canvas.DrawPath(path, stroke);
        }
    }

    private static void DrawAxis(SKCanvas canvas, SKPoint from, SKPoint to, SKColor color, string label)
    {
        using var p = new SKPaint { Color = color, StrokeWidth = 2, IsAntialias = true };
        using var font = new SKFont { Size = 11 };
        canvas.DrawLine(from, to, p);
        canvas.DrawText(label, to.X + 4, to.Y + 4, SKTextAlign.Left, font, p);
    }

    private static ModelBounds ReadRect(PdfDocument pdf, DictionaryToken annot)
    {
        var arr = GetArray(pdf, annot, "Rect");
        if (arr.Count >= 4 &&
            Resolve(pdf, arr[0]) is NumericToken n0 &&
            Resolve(pdf, arr[1]) is NumericToken n1 &&
            Resolve(pdf, arr[2]) is NumericToken n2 &&
            Resolve(pdf, arr[3]) is NumericToken n3)
        {
            return ModelBounds.FromEdges(n0.Double, n1.Double, n2.Double, n3.Double);
        }
        return ModelBounds.FromEdges(72, 120, 440, 420);
    }
}
