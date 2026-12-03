using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;
using PDFStudio.Security;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using static PDFStudio.Core.Pdf.PdfTokenNavigator;

namespace PDFStudio.Core.Multimedia;

public sealed record WavPcmInfo(
    int SampleRate,
    int Channels,
    int BitsPerSample,
    byte[] PcmData,
    double DurationSeconds);

public sealed record PdfMediaAnnotationInfo(
    int ObjectNumber,
    int PageNumber,
    string Subtype,
    string Title,
    string? Contents,
    string? MediaFileName,
    string? MimeType,
    string? ActionType,
    bool HasPosterAppearance,
    ModelBounds Rect);

public sealed record MediaPreservationReport(
    bool AllPreserved,
    int SourceMediaCount,
    int OutputMediaCount,
    int Source3DCount,
    int Output3DCount,
    IReadOnlyList<string> Differences);

/// <summary>
/// Motor de comentários de áudio (/Sound), mídia legada (/Screen + Rendition), RichMedia,
/// pôsteres (/AP /N), ações multimídia (/A /S) e verificação de preservação estrutural.
/// </summary>
public static partial class PdfMultimediaAndSoundEngine
{
    public static WavPcmInfo ParseWav(byte[] wavBytes)
    {
        ArgumentNullException.ThrowIfNull(wavBytes);
        if (wavBytes.Length < 44 ||
            Encoding.ASCII.GetString(wavBytes, 0, 4) != "RIFF" ||
            Encoding.ASCII.GetString(wavBytes, 8, 4) != "WAVE")
        {
            throw new InvalidDataException("Arquivo WAV RIFF/PCM inválido.");
        }

        int channels = 1;
        int sampleRate = 8000;
        int bitsPerSample = 16;
        bool foundFmt = false;
        byte[]? pcm = null;

        int pos = 12;
        while (pos + 8 <= wavBytes.Length)
        {
            string chunkId = Encoding.ASCII.GetString(wavBytes, pos, 4);
            int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(wavBytes.AsSpan(pos + 4, 4));
            int dataStart = pos + 8;
            if (chunkSize < 0 || dataStart + chunkSize > wavBytes.Length)
                break;

            if (chunkId == "fmt " && chunkSize >= 16)
            {
                ushort audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.AsSpan(dataStart, 2));
                if (audioFormat != 1)
                    throw new NotSupportedException($"Formato WAV {audioFormat} não suportado; use PCM (1).");
                channels = Math.Max(1, (int)BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.AsSpan(dataStart + 2, 2)));
                sampleRate = Math.Max(1000, BinaryPrimitives.ReadInt32LittleEndian(wavBytes.AsSpan(dataStart + 4, 4)));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.AsSpan(dataStart + 14, 2));
                if (bitsPerSample is not (8 or 16))
                    throw new NotSupportedException($"Resolução PCM {bitsPerSample} bits não suportada; use 8 ou 16 bits.");
                foundFmt = true;
            }
            else if (chunkId == "data")
            {
                pcm = wavBytes.AsSpan(dataStart, chunkSize).ToArray();
            }

            pos = dataStart + chunkSize + (chunkSize & 1);
        }

        if (!foundFmt || pcm is null)
            throw new InvalidDataException("Blocos fmt ou data ausentes no arquivo WAV.");

        double bytesPerSecond = sampleRate * channels * (bitsPerSample / 8.0);
        double duration = bytesPerSecond > 0 ? pcm.Length / bytesPerSecond : 0;
        return new WavPcmInfo(sampleRate, channels, bitsPerSample, pcm, duration);
    }

    public static byte[] BuildWav(byte[] pcmData, int sampleRate, int channels, int bitsPerSample)
    {
        ArgumentNullException.ThrowIfNull(pcmData);
        if (bitsPerSample is not (8 or 16))
            throw new ArgumentOutOfRangeException(nameof(bitsPerSample), "Use 8 ou 16 bits por amostra.");

        int blockAlign = channels * (bitsPerSample / 8);
        int byteRate = sampleRate * blockAlign;
        var wav = new byte[44 + pcmData.Length];

        Encoding.ASCII.GetBytes("RIFF", wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + pcmData.Length);
        Encoding.ASCII.GetBytes("WAVE", wav.AsSpan(8, 4));
        Encoding.ASCII.GetBytes("fmt ", wav.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(22, 2), (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), byteRate);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(32, 2), (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(34, 2), (ushort)bitsPerSample);
        Encoding.ASCII.GetBytes("data", wav.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), pcmData.Length);
        pcmData.CopyTo(wav.AsSpan(44));
        return wav;
    }

    public static byte[] GenerateToneWav(double frequencyHz = 440, double durationSeconds = 0.25, int sampleRate = 8000)
    {
        int sampleCount = Math.Max(64, (int)Math.Round(sampleRate * durationSeconds));
        var pcm = new byte[sampleCount * 2];
        for (int i = 0; i < sampleCount; i++)
        {
            double env = Math.Min(1.0, Math.Min(i, sampleCount - 1 - i) / (sampleRate * 0.01 + 1.0));
            short s = (short)Math.Round(Math.Sin(2.0 * Math.PI * frequencyHz * i / sampleRate) * 12000.0 * env);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2), s);
        }
        return BuildWav(pcm, sampleRate, channels: 1, bitsPerSample: 16);
    }

    public static int AddSoundComment(
        string sourcePdf,
        string destinationPdf,
        int pageNumber,
        byte[] wavBytes,
        string title = "Comentário de Áudio",
        string contents = "Gravação de voz anexada",
        ModelBounds? bounds = null)
    {
        var wav = ParseWav(wavBytes);
        var bigEndianPcm = ToPdfSoundStreamBytes(wav.PcmData, wav.BitsPerSample);
        var box = bounds ?? ModelBounds.FromEdges(72, 680, 128, 720);
        int annotObj = 0;

        AppendPageAnnotation(sourcePdf, destinationPdf, pageNumber, (pageObj, nextStart) =>
        {
            int next = nextStart;
            int soundObj = next++;
            var soundDict = string.Create(
                CultureInfo.InvariantCulture,
                $"<< /Type /Sound /R {wav.SampleRate} /C {wav.Channels} /B {wav.BitsPerSample} /E /Signed /Length {bigEndianPcm.Length} >>");

            var posterPng = RenderDefaultPosterPngBytes(
                "SOUND",
                title,
                $"{wav.DurationSeconds:0.1} s ({wav.SampleRate} Hz)",
                new SKColor(15, 118, 110));
            var (posterFormObj, posterObjs) = BuildPosterFormXObject(ref next, box, posterPng);

            annotObj = next++;
            var annotDict = BuildBaseAnnotDict(
                "Sound",
                box,
                pageObj,
                title,
                "Áudio",
                contents,
                $" /Name /Speaker /Sound {soundObj} 0 R /AP << /N {posterFormObj} 0 R >>");

            var objs = new List<(int, byte[])>(posterObjs.Count + 2)
            {
                (soundObj, PdfAEngine.BuildStreamObjBytes(soundObj, soundDict, bigEndianPcm))
            };
            objs.AddRange(posterObjs);
            objs.Add((annotObj, ObjBytes(annotObj, annotDict)));
            return (annotObj, objs);
        });

        return annotObj;
    }

    public static int AddScreenRenditionAnnotation(
        string sourcePdf,
        string destinationPdf,
        int pageNumber,
        string mediaFilePath,
        string mimeType = "video/mp4",
        string title = "Mídia Legada (Screen)",
        string contents = "Rendição de vídeo/áudio embutida",
        ModelBounds? bounds = null)
    {
        var fullMedia = Path.GetFullPath(mediaFilePath);
        if (!File.Exists(fullMedia)) throw new FileNotFoundException("Arquivo de mídia não encontrado.", fullMedia);
        var mediaBytes = File.ReadAllBytes(fullMedia);
        var fileName = Path.GetFileName(fullMedia);
        var box = bounds ?? ModelBounds.FromEdges(72, 460, 312, 620);
        int annotObj = 0;

        AppendPageAnnotation(sourcePdf, destinationPdf, pageNumber, (pageObj, nextStart) =>
        {
            int next = nextStart;
            int efObj = next++;
            int fsObj = next++;
            int clipObj = next++;
            int rendObj = next++;
            var posterPng = RenderDefaultPosterPngBytes(
                "SCREEN RENDITION",
                title,
                $"{fileName} ({mimeType})",
                new SKColor(30, 64, 175));
            var (posterFormObj, posterObjs) = BuildPosterFormXObject(ref next, box, posterPng);
            annotObj = next++;

            var efDict = $"<< /Type /EmbeddedFile /Subtype {PdfNameFromMime(mimeType)} /Params << /Size {mediaBytes.Length} >> /Length {mediaBytes.Length} >>";
            var fsDict = $"<< /Type /Filespec /F {PdfDictionaryText.TextString(fileName)} /UF {PdfDictionaryText.TextString(fileName)} /EF << /F {efObj} 0 R /UF {efObj} 0 R >> >>";
            var clipDict = $"<< /Type /MediaClip /S /MCD /N {PdfDictionaryText.TextString(title)} /CT {PdfDictionaryText.TextString(mimeType)} /D {fsObj} 0 R >>";
            var rendDict = $"<< /Type /Rendition /S /MR /N {PdfDictionaryText.TextString(title)} /C {clipObj} 0 R >>";
            var actionDict = $"<< /S /Rendition /OP 0 /AN {annotObj} 0 R /R {rendObj} 0 R >>";

            var annotDict = BuildBaseAnnotDict(
                "Screen",
                box,
                pageObj,
                title,
                "Mídia Legada",
                contents,
                $" /A {actionDict} /AP << /N {posterFormObj} 0 R >>");

            var objs = new List<(int, byte[])>(posterObjs.Count + 5)
            {
                (efObj, PdfAEngine.BuildStreamObjBytes(efObj, efDict, mediaBytes)),
                (fsObj, ObjBytes(fsObj, fsDict)),
                (clipObj, ObjBytes(clipObj, clipDict)),
                (rendObj, ObjBytes(rendObj, rendDict))
            };
            objs.AddRange(posterObjs);
            objs.Add((annotObj, ObjBytes(annotObj, annotDict)));
            return (annotObj, objs);
        });

        return annotObj;
    }

    public static int AddRichMediaAnnotation(
        string sourcePdf,
        string destinationPdf,
        int pageNumber,
        string mediaFilePath,
        string title = "RichMedia Vídeo/Áudio",
        string contents = "Mídia interativa com pôster",
        byte[]? posterPngBytes = null,
        string subtypeTag = "Video",
        ModelBounds? bounds = null)
    {
        var fullMedia = Path.GetFullPath(mediaFilePath);
        if (!File.Exists(fullMedia)) throw new FileNotFoundException("Arquivo RichMedia não encontrado.", fullMedia);
        var mediaBytes = File.ReadAllBytes(fullMedia);
        var fileName = Path.GetFileName(fullMedia);
        var mimeType = GuessMimeType(fileName);
        var box = bounds ?? ModelBounds.FromEdges(72, 260, 332, 430);
        int annotObj = 0;

        AppendPageAnnotation(sourcePdf, destinationPdf, pageNumber, (pageObj, nextStart) =>
        {
            int next = nextStart;
            int efObj = next++;
            int fsObj = next++;
            int instObj = next++;
            int cfgObj = next++;
            int contentObj = next++;
            var effectivePoster = posterPngBytes is { Length: > 0 }
                ? posterPngBytes
                : RenderDefaultPosterPngBytes("RICHMEDIA", title, fileName, new SKColor(109, 40, 217));
            var (posterFormObj, posterObjs) = BuildPosterFormXObject(ref next, box, effectivePoster);
            annotObj = next++;

            var efDict = $"<< /Type /EmbeddedFile /Subtype {PdfNameFromMime(mimeType)} /Params << /Size {mediaBytes.Length} >> /Length {mediaBytes.Length} >>";
            var fsDict = $"<< /Type /Filespec /F {PdfDictionaryText.TextString(fileName)} /UF {PdfDictionaryText.TextString(fileName)} /EF << /F {efObj} 0 R /UF {efObj} 0 R >> >>";
            var instDict = $"<< /Type /RichMediaInstance /Subtype /{SanitizePdfName(subtypeTag)} /Asset {fsObj} 0 R >>";
            var cfgDict = $"<< /Type /RichMediaConfiguration /Subtype /{SanitizePdfName(subtypeTag)} /Name {PdfDictionaryText.TextString(title)} /Instances [{instObj} 0 R] >>";
            var contentDict = $"<< /Type /RichMediaContent /Assets << /Names [{PdfDictionaryText.TextString(fileName)} {fsObj} 0 R] >> /Configurations [{cfgObj} 0 R] >>";
            var settingsDict = "<< /Type /RichMediaSettings /Activation << /Condition /XA >> /Deactivation << /Condition /XD >> >>";

            var annotDict = BuildBaseAnnotDict(
                "RichMedia",
                box,
                pageObj,
                title,
                "RichMedia",
                contents,
                $" /RichMediaContent {contentObj} 0 R /RichMediaSettings {settingsDict} /AP << /N {posterFormObj} 0 R >>");

            var objs = new List<(int, byte[])>(posterObjs.Count + 6)
            {
                (efObj, PdfAEngine.BuildStreamObjBytes(efObj, efDict, mediaBytes)),
                (fsObj, ObjBytes(fsObj, fsDict)),
                (instObj, ObjBytes(instObj, instDict)),
                (cfgObj, ObjBytes(cfgObj, cfgDict)),
                (contentObj, ObjBytes(contentObj, contentDict))
            };
            objs.AddRange(posterObjs);
            objs.Add((annotObj, ObjBytes(annotObj, annotDict)));
            return (annotObj, objs);
        });

        return annotObj;
    }

    public static int AddMediaAction(
        string sourcePdf,
        string destinationPdf,
        int pageNumber,
        string actionSubtype,
        string title = "Ação Multimídia",
        byte[]? soundWavBytes = null,
        string? mediaFilePath = null,
        string? mediaMimeType = null,
        int? target3DAnnotObjNum = null,
        string? viewName = null,
        ModelBounds? bounds = null)
    {
        var kind = string.IsNullOrWhiteSpace(actionSubtype) ? "Sound" : actionSubtype.Trim();
        var box = bounds ?? ModelBounds.FromEdges(72, 180, 260, 212);
        int annotObj = 0;

        AppendPageAnnotation(sourcePdf, destinationPdf, pageNumber, (pageObj, nextStart) =>
        {
            int next = nextStart;
            var objs = new List<(int, byte[])>();
            string actionDict;
            string subtitle;

            if (string.Equals(kind, "GoTo3DView", StringComparison.OrdinalIgnoreCase))
            {
                if (target3DAnnotObjNum is not > 0)
                    throw new ArgumentException("Informe o número de objeto da anotação 3D para a ação GoTo3DView.", nameof(target3DAnnotObjNum));
                var v = string.IsNullOrWhiteSpace(viewName) ? "Isometric" : viewName.Trim();
                actionDict = $"<< /S /GoTo3DView /TA {target3DAnnotObjNum.Value} 0 R /V {PdfDictionaryText.TextString(v)} >>";
                subtitle = $"Vista 3D: {v}";
            }
            else if (string.Equals(kind, "Rendition", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(mediaFilePath))
            {
                var fullMedia = Path.GetFullPath(mediaFilePath);
                if (!File.Exists(fullMedia)) throw new FileNotFoundException("Arquivo de mídia da ação não encontrado.", fullMedia);
                var mediaBytes = File.ReadAllBytes(fullMedia);
                var fileName = Path.GetFileName(fullMedia);
                var mime = string.IsNullOrWhiteSpace(mediaMimeType) ? GuessMimeType(fileName) : mediaMimeType;
                int efObj = next++;
                int fsObj = next++;
                int clipObj = next++;
                int rendObj = next++;
                objs.Add((efObj, PdfAEngine.BuildStreamObjBytes(efObj, $"<< /Type /EmbeddedFile /Subtype {PdfNameFromMime(mime)} /Length {mediaBytes.Length} >>", mediaBytes)));
                objs.Add((fsObj, ObjBytes(fsObj, $"<< /Type /Filespec /F {PdfDictionaryText.TextString(fileName)} /UF {PdfDictionaryText.TextString(fileName)} /EF << /F {efObj} 0 R /UF {efObj} 0 R >> >>")));
                objs.Add((clipObj, ObjBytes(clipObj, $"<< /Type /MediaClip /S /MCD /N {PdfDictionaryText.TextString(title)} /CT {PdfDictionaryText.TextString(mime)} /D {fsObj} 0 R >>")));
                objs.Add((rendObj, ObjBytes(rendObj, $"<< /Type /Rendition /S /MR /N {PdfDictionaryText.TextString(title)} /C {clipObj} 0 R >>")));
                actionDict = $"<< /S /Rendition /OP 0 /R {rendObj} 0 R >>";
                subtitle = fileName;
            }
            else
            {
                var wav = ParseWav(soundWavBytes is { Length: > 0 } ? soundWavBytes : GenerateToneWav());
                var pcmBe = ToPdfSoundStreamBytes(wav.PcmData, wav.BitsPerSample);
                int soundObj = next++;
                objs.Add((soundObj, PdfAEngine.BuildStreamObjBytes(
                    soundObj,
                    string.Create(CultureInfo.InvariantCulture, $"<< /Type /Sound /R {wav.SampleRate} /C {wav.Channels} /B {wav.BitsPerSample} /E /Signed /Length {pcmBe.Length} >>"),
                    pcmBe)));
                actionDict = $"<< /S /Sound /Sound {soundObj} 0 R /Volume 1.0 /Synchronous false /Repeat false >>";
                subtitle = $"Tocar som ({wav.DurationSeconds:0.1} s)";
            }

            var posterPng = RenderDefaultPosterPngBytes($"ACTION /{kind}", title, subtitle, new SKColor(180, 83, 9));
            var (posterFormObj, posterObjs) = BuildPosterFormXObject(ref next, box, posterPng);
            objs.AddRange(posterObjs);

            annotObj = next++;
            var annotDict = BuildBaseAnnotDict(
                "Link",
                box,
                pageObj,
                title,
                "Ação Multimídia",
                subtitle,
                $" /A {actionDict} /BS << /W 1 >> /AP << /N {posterFormObj} 0 R >>");
            objs.Add((annotObj, ObjBytes(annotObj, annotDict)));
            return (annotObj, objs);
        });

        return annotObj;
    }

    public static IReadOnlyList<PdfMediaAnnotationInfo> InspectMultimedia(string pdfPath, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        var items = new List<PdfMediaAnnotationInfo>();
        using var pdf = PdfDocument.Open(full, PdfReadOptions.Create());
        for (int p = 1; p <= pdf.NumberOfPages; p++)
        {
            ct.ThrowIfCancellationRequested();
            var pageDict = FindPage(pdf, p - 1, ct);
            if (pageDict is null || !Has(pageDict, "Annots")) continue;
            var annots = GetArray(pdf, pageDict, "Annots");
            if (annots.Count == 0) continue;

            for (int i = 0; i < annots.Count; i++)
            {
                var rawToken = annots[i];
                int objNum = rawToken is IndirectReferenceToken ir ? (int)ir.Data.ObjectNumber : -(p * 1000 + i);
                var annot = ResolveDictionary(pdf, rawToken);
                if (annot is null) continue;

                var subtype = GetName(annot, "Subtype");
                var action = GetDictionary(pdf, annot, "A");
                var actionType = action is not null ? GetName(action, "S") : null;
                bool isMediaAction = actionType is "Sound" or "Rendition" or "GoTo3DView" or "Movie";
                if (subtype is not ("Sound" or "Screen" or "RichMedia" or "3D") && !isMediaAction)
                    continue;

                var title = ArticleThreadLinks.TextString(pdf, Get(annot, "T"))
                    ?? ArticleThreadLinks.TextString(pdf, Get(annot, "NM"))
                    ?? subtype
                    ?? "Mídia";
                var contents = ArticleThreadLinks.TextString(pdf, Get(annot, "Contents"));
                var rect = ReadRect(pdf, annot);
                bool hasPoster = GetDictionary(pdf, annot, "AP") is { } ap && Has(ap, "N");

                string? fileName = null;
                string? mimeType = null;
                if (subtype == "Sound" || actionType == "Sound")
                {
                    fileName = $"sound_{Math.Abs(objNum)}.wav";
                    mimeType = "audio/wav";
                }
                else if (subtype == "3D")
                {
                    var s3d = GetStream(pdf, annot, "3DD");
                    var dSub = s3d is not null ? GetName(s3d.StreamDictionary, "Subtype") : "U3D";
                    fileName = $"model_{Math.Abs(objNum)}.{(dSub == "PRC" ? "prc" : "u3d")}";
                    mimeType = dSub == "PRC" ? "model/prc" : "model/u3d";
                }
                else if (subtype == "Screen" || actionType == "Rendition")
                {
                    var rend = action is not null ? GetDictionary(pdf, action, "R") : null;
                    var clip = rend is not null ? GetDictionary(pdf, rend, "C") : null;
                    var spec = clip is not null ? GetDictionary(pdf, clip, "D") : null;
                    fileName = ArticleThreadLinks.TextString(pdf, Get(spec, "UF") ?? Get(spec, "F"));
                    mimeType = ArticleThreadLinks.TextString(pdf, Get(clip, "CT"));
                }
                else if (subtype == "RichMedia")
                {
                    var spec = FindRichMediaFilespec(pdf, annot, out var foundName);
                    fileName = foundName ?? ArticleThreadLinks.TextString(pdf, Get(spec, "UF") ?? Get(spec, "F"));
                    mimeType = fileName is not null ? GuessMimeType(fileName) : null;
                }

                items.Add(new PdfMediaAnnotationInfo(
                    objNum,
                    p,
                    subtype ?? "Link",
                    title,
                    contents,
                    fileName,
                    mimeType,
                    actionType,
                    hasPoster,
                    rect));
            }
        }

        return items;
    }

    public static string ExtractMediaForPlayback(
        string pdfPath,
        int annotObjectNumber,
        string outputDirectory,
        CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);
        Directory.CreateDirectory(outputDirectory);

        using var pdf = PdfDocument.Open(full, PdfReadOptions.Create());
        var annot = FindAnnotationByObjectNumber(pdf, annotObjectNumber, ct)
            ?? throw new InvalidDataException($"Anotação multimídia objeto {annotObjectNumber} não encontrada.");

        var subtype = GetName(annot, "Subtype");
        var action = GetDictionary(pdf, annot, "A");
        var actionType = action is not null ? GetName(action, "S") : null;

        if (subtype == "Sound" || actionType == "Sound")
        {
            var soundTarget = subtype == "Sound" ? annot : action!;
            var soundStream = GetStream(pdf, soundTarget, "Sound")
                ?? throw new InvalidDataException("Stream /Sound ausente na anotação.");
            if (!PdfStreamDecoder.TryDecode(pdf, soundStream, out var rawPcm, out var err))
                throw new InvalidDataException(err);

            int rate = ReadIntOrDefault(pdf, soundStream.StreamDictionary, "R", 8000);
            int channels = ReadIntOrDefault(pdf, soundStream.StreamDictionary, "C", 1);
            int bits = ReadIntOrDefault(pdf, soundStream.StreamDictionary, "B", 16);
            var pcmLe = FromPdfSoundStreamBytes(rawPcm, bits);
            var wav = BuildWav(pcmLe, rate, channels, bits);
            var outWav = Path.Combine(outputDirectory, $"sound_{annotObjectNumber}.wav");
            File.WriteAllBytes(outWav, wav);
            return outWav;
        }

        if (subtype == "3D")
        {
            var s3d = GetStream(pdf, annot, "3DD")
                ?? throw new InvalidDataException("Stream /3DD ausente na anotação 3D.");
            if (!PdfStreamDecoder.TryDecode(pdf, s3d, out var bytes3d, out var err))
                throw new InvalidDataException(err);
            var ext = GetName(s3d.StreamDictionary, "Subtype") == "PRC" ? "prc" : "u3d";
            var out3d = Path.Combine(outputDirectory, $"model_{annotObjectNumber}.{ext}");
            File.WriteAllBytes(out3d, bytes3d);
            return out3d;
        }

        DictionaryToken? fs = null;
        string? suggestedName = null;
        if (subtype == "Screen" || actionType == "Rendition")
        {
            var rend = action is not null ? GetDictionary(pdf, action, "R") : null;
            var clip = rend is not null ? GetDictionary(pdf, rend, "C") : null;
            fs = clip is not null ? GetDictionary(pdf, clip, "D") : null;
        }
        else if (subtype == "RichMedia")
        {
            fs = FindRichMediaFilespec(pdf, annot, out suggestedName);
        }

        if (fs is null)
            throw new InvalidDataException($"A anotação {subtype} ({annotObjectNumber}) não possui stream de mídia extraível.");

        var ef = GetDictionary(pdf, fs, "EF");
        var mediaStream = (ef is not null ? GetStream(pdf, ef, "UF") ?? GetStream(pdf, ef, "F") : null)
            ?? throw new InvalidDataException("Stream /EF embutido ausente.");
        if (!PdfStreamDecoder.TryDecode(pdf, mediaStream, out var mediaBytes, out var decodeErr))
            throw new InvalidDataException(decodeErr);

        var fileName = Path.GetFileName(
            suggestedName
            ?? ArticleThreadLinks.TextString(pdf, Get(fs, "UF") ?? Get(fs, "F"))
            ?? $"media_{annotObjectNumber}.bin");
        if (string.IsNullOrWhiteSpace(fileName)) fileName = $"media_{annotObjectNumber}.bin";

        var outPath = Path.Combine(outputDirectory, fileName);
        File.WriteAllBytes(outPath, mediaBytes);
        return outPath;
    }

    public static string RenderPosterPng(
        string pdfPath,
        int annotObjectNumber,
        string outputPngPath,
        int width = 360,
        int height = 220,
        CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        var info = InspectMultimedia(full, ct).FirstOrDefault(m => m.ObjectNumber == annotObjectNumber);
        using var pdf = PdfDocument.Open(full, PdfReadOptions.Create());
        var annot = FindAnnotationByObjectNumber(pdf, annotObjectNumber, ct);

        byte[]? embeddedPosterBytes = null;
        if (annot is not null && GetDictionary(pdf, annot, "AP") is { } ap)
        {
            var form = GetStream(pdf, ap, "N");
            var res = form is not null ? GetDictionary(pdf, form.StreamDictionary, "Resources") : null;
            var xobjs = res is not null ? GetDictionary(pdf, res, "XObject") : null;
            if (xobjs is not null && xobjs.Data.Count > 0)
            {
                var firstKey = xobjs.Data.Keys.First();
                var imgStream = GetStream(pdf, xobjs, firstKey);
                if (imgStream is not null)
                    embeddedPosterBytes = imgStream.Data.ToArray();
            }
        }

        byte[] pngBytes;
        if (embeddedPosterBytes is { Length: > 0 } && TryResizePosterToPng(embeddedPosterBytes, width, height, out var resized))
        {
            pngBytes = resized;
        }
        else
        {
            pngBytes = RenderDefaultPosterPngBytes(
                info?.Subtype.ToUpperInvariant() ?? "MEDIA",
                info?.Title ?? $"Anotação #{annotObjectNumber}",
                info?.MediaFileName ?? info?.Contents ?? "Pôster Multimídia",
                new SKColor(30, 58, 138),
                width,
                height);
        }

        var fullOut = Path.GetFullPath(outputPngPath);
        var dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(fullOut, pngBytes);
        return fullOut;
    }

    public static MediaPreservationReport VerifyPreservationRoundTrip(
        string sourcePdf,
        string rewrittenPdf,
        CancellationToken ct = default)
    {
        var src = InspectMultimedia(sourcePdf, ct);
        var dst = InspectMultimedia(rewrittenPdf, ct);
        var diffs = new List<string>();

        int srcMedia = src.Count(x => x.Subtype != "3D");
        int dstMedia = dst.Count(x => x.Subtype != "3D");
        int src3d = src.Count(x => x.Subtype == "3D");
        int dst3d = dst.Count(x => x.Subtype == "3D");

        var dstBuckets = dst
            .GroupBy(x => $"{x.PageNumber}:{x.Subtype}:{x.Title}")
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (var g in src.GroupBy(x => $"{x.PageNumber}:{x.Subtype}:{x.Title}"))
        {
            int dstCount = dstBuckets.TryGetValue(g.Key, out var n) ? n : 0;
            if (dstCount < g.Count())
                diffs.Add($"Elemento ausente após regravação: {g.Key} (origem={g.Count()}, destino={dstCount}).");
        }

        return new MediaPreservationReport(
            diffs.Count == 0 && dst.Count >= src.Count,
            srcMedia,
            dstMedia,
            src3d,
            dst3d,
            diffs);
    }

    internal static void AppendPageAnnotation(
        string sourcePdf,
        string destinationPdf,
        int pageNumber,
        Func<int, int, (int AnnotObj, IReadOnlyList<(int ObjNum, byte[] Body)> Objects)> buildObjects)
    {
        if (pageNumber < 1) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var stage = Directory.CreateTempSubdirectory("pdfstudio-media-");
        try
        {
            string patchBase = fullSource;
            var directBytes = File.ReadAllBytes(fullSource);
            using var directReader = PdfTextObjectReader.OpenSignatureSnapshot(directBytes);

            int pageObj;
            using (var pdf = PdfDocument.Open(fullSource, PdfReadOptions.Create()))
            {
                if (pageNumber > pdf.NumberOfPages)
                    throw new ArgumentOutOfRangeException(nameof(pageNumber), $"Página {pageNumber} excede o total ({pdf.NumberOfPages}).");
                _ = FindPage(pdf, pageNumber - 1, CancellationToken.None, out var pageRefStr)
                    ?? throw new InvalidDataException($"Página {pageNumber} não encontrada.");
                (pageObj, _) = PdfDictionaryText.ReadReference(pageRefStr + " R", 0);
                if (pageObj <= 0)
                    throw new InvalidDataException($"Referência inválida para página {pageNumber}: {pageRefStr}");
            }

            PdfTextObjectReader reader = directReader;
            byte[] baseBytes = directBytes;
            if (directReader.DictionaryOf(pageObj) is null)
            {
                var unpacked = Path.Combine(stage.FullName, "unpacked.pdf");
                var qpdf = new QpdfTool();
                var prep = qpdf.Run([fullSource, "--object-streams=disable", unpacked], CancellationToken.None);
                if (prep.Success)
                {
                    patchBase = unpacked;
                    baseBytes = File.ReadAllBytes(patchBase);
                    reader = PdfTextObjectReader.OpenSignatureSnapshot(baseBytes);
                }
            }

            try
            {
                var pageDict = reader.DictionaryOf(pageObj)
                    ?? throw new InvalidDataException($"Dicionário da página {pageObj} não encontrado.");

                int nextStart = Math.Max(
                    reader.HighestIndexedObject,
                    PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(baseBytes), reader.HighestIndexedObject)) + 1;

                var (annotObj, extraObjects) = buildObjects(pageObj, nextStart);
                var (updatedPageDict, extraAnnotArrayObj) = UpdatePageAnnots(reader, pageDict, annotObj);

                var allObjects = new List<(int, byte[])>(extraObjects.Count + 2);
                allObjects.AddRange(extraObjects);
                if (extraAnnotArrayObj is { } arrPatch)
                    allObjects.Add(arrPatch);
                allObjects.Add((pageObj, ObjBytes(pageObj, updatedPageDict)));

                int highestObj = Math.Max(nextStart, allObjects.Max(x => x.Item1));
                var destDir = Path.GetDirectoryName(fullDest);
                if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

                PdfAEngine.AppendIncrementalObjects(
                    baseBytes,
                    fullDest,
                    allObjects,
                    highestObj,
                    reader.RootObjectNumber(),
                    reader);
            }
            finally
            {
                if (!ReferenceEquals(reader, directReader))
                    reader.Dispose();
            }
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    internal static (int FormObjNum, IReadOnlyList<(int ObjNum, byte[] Body)> Objects) BuildPosterFormXObject(
        ref int nextObj,
        ModelBounds box,
        byte[] posterPngBytes)
    {
        using var bmp = SKBitmap.Decode(posterPngBytes)
            ?? throw new InvalidDataException("Imagem de pôster PNG inválida.");
        using var rgb = EnsureOpaqueRgbBitmap(bmp);
        using var img = SKImage.FromBitmap(rgb);
        using var jpeg = img.Encode(SKEncodedImageFormat.Jpeg, 88)
            ?? throw new InvalidOperationException("Falha ao codificar pôster JPEG.");
        var jpegBytes = jpeg.ToArray();

        int imgObj = nextObj++;
        int formObj = nextObj++;
        double bw = Math.Max(24, Math.Abs(box.Right - box.Left));
        double bh = Math.Max(18, Math.Abs(box.Top - box.Bottom));

        var imgDict = string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /XObject /Subtype /Image /Width {rgb.Width} /Height {rgb.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpegBytes.Length} >>");
        var formStream = Encoding.ASCII.GetBytes(string.Create(
            CultureInfo.InvariantCulture,
            $"q\n{bw:0.###} 0 0 {bh:0.###} 0 0 cm\n/Im0 Do\nQ\n"));
        var formDict = string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /XObject /Subtype /Form /FormType 1 /BBox [0 0 {bw:0.###} {bh:0.###}] /Resources << /XObject << /Im0 {imgObj} 0 R >> >> /Length {formStream.Length} >>");

        var list = new List<(int, byte[])>(2)
        {
            (imgObj, PdfAEngine.BuildStreamObjBytes(imgObj, imgDict, jpegBytes)),
            (formObj, PdfAEngine.BuildStreamObjBytes(formObj, formDict, formStream))
        };
        return (formObj, list);
    }

    internal static byte[] RenderDefaultPosterPngBytes(
        string badge,
        string title,
        string subtitle,
        SKColor accent,
        int width = 360,
        int height = 220)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(15, 23, 42));

        using var border = new SKPaint { Color = accent, Style = SKPaintStyle.Stroke, StrokeWidth = 4, IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(6, 6, width - 6, height - 6), 12, 12, border);

        using var badgePaint = new SKPaint { Color = accent, Style = SKPaintStyle.Fill, IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(18, 18, Math.Min(width - 18, 220), 46), 6, 6, badgePaint);

        using var badgeFont = new SKFont { Size = 13 };
        using var whitePaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.DrawText(Truncate(badge, 24), 28, 37, SKTextAlign.Left, badgeFont, whitePaint);

        using var circlePaint = new SKPaint { Color = new SKColor(255, 255, 255, 36), Style = SKPaintStyle.Fill, IsAntialias = true };
        float cx = width - 48;
        float cy = 54;
        canvas.DrawCircle(cx, cy, 22, circlePaint);
        using var triBuilder = new SKPathBuilder();
        triBuilder.MoveTo(cx - 6, cy - 10);
        triBuilder.LineTo(cx + 12, cy);
        triBuilder.LineTo(cx - 6, cy + 10);
        triBuilder.Close();
        using var tri = triBuilder.Detach();
        canvas.DrawPath(tri, whitePaint);

        using var titleFont = new SKFont { Size = 18 };
        canvas.DrawText(Truncate(title, 34), 20, height * 0.54f, SKTextAlign.Left, titleFont, whitePaint);

        using var subFont = new SKFont { Size = 13 };
        using var subPaint = new SKPaint { Color = new SKColor(203, 213, 225), IsAntialias = true };
        canvas.DrawText(Truncate(subtitle, 46), 20, height * 0.72f, SKTextAlign.Left, subFont, subPaint);

        using var img = SKImage.FromBitmap(bitmap);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    internal static byte[] ObjBytes(int objNum, string body) =>
        Encoding.Latin1.GetBytes($"{objNum} 0 obj\n{body}\nendobj\n");

    private static string BuildBaseAnnotDict(
        string subtype,
        ModelBounds box,
        int pageObj,
        string title,
        string subj,
        string contents,
        string extraEntries) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /Annot /Subtype /{subtype} /Rect [{box.Left:0.###} {box.Bottom:0.###} {box.Right:0.###} {box.Top:0.###}] /P {pageObj} 0 R /F 4 /T {PdfDictionaryText.TextString(title)} /Subj {PdfDictionaryText.TextString(subj)} /Contents {PdfDictionaryText.TextString(contents)}{extraEntries} >>");

    private static (string UpdatedPageDict, (int ObjNum, byte[] Body)? ArrayPatch) UpdatePageAnnots(
        PdfTextObjectReader reader,
        string pageDict,
        int annotObj)
    {
        int keyEnd = PdfDictionaryText.FindTopLevelKey(pageDict, "Annots");
        if (keyEnd < 0)
            return (PdfAEngine.SetEntry(pageDict, "Annots", $"[{annotObj} 0 R]"), null);

        int vs = PdfDictionaryText.SkipWhitespace(pageDict, keyEnd);
        if (vs < pageDict.Length && pageDict[vs] == '[')
        {
            int ve = PdfDictionaryText.SkipValue(pageDict, vs);
            string existing = pageDict[vs..ve];
            int close = existing.LastIndexOf(']');
            string updatedArr = close > 0
                ? existing[..close] + $" {annotObj} 0 R]"
                : $"[{annotObj} 0 R]";
            return (pageDict[..vs] + updatedArr + pageDict[ve..], null);
        }

        var (arrObj, _) = PdfDictionaryText.ReadReference(pageDict, vs);
        if (arrObj > 0 && reader.ObjectBodyOf(arrObj) is { } arrBody)
        {
            int open = arrBody.IndexOf('[');
            int close = arrBody.LastIndexOf(']');
            if (open >= 0 && close > open)
            {
                string updatedBody = arrBody[open..close] + $" {annotObj} 0 R]";
                return (pageDict, (arrObj, ObjBytes(arrObj, updatedBody)));
            }
        }

        return (PdfAEngine.SetEntry(pageDict, "Annots", $"[{annotObj} 0 R]"), null);
    }

    private static DictionaryToken? FindAnnotationByObjectNumber(PdfDocument pdf, int targetObj, CancellationToken ct)
    {
        for (int p = 1; p <= pdf.NumberOfPages; p++)
        {
            ct.ThrowIfCancellationRequested();
            var page = FindPage(pdf, p - 1, ct);
            var annots = page is not null ? GetArray(pdf, page, "Annots") : [];
            if (annots.Count == 0) continue;
            foreach (var token in annots)
            {
                if (token is IndirectReferenceToken ir && (int)ir.Data.ObjectNumber == targetObj)
                    return ResolveDictionary(pdf, token);
            }
        }
        return null;
    }

    private static DictionaryToken? FindRichMediaFilespec(PdfDocument pdf, DictionaryToken annot, out string? name)
    {
        name = null;
        var content = GetDictionary(pdf, annot, "RichMediaContent");
        if (content is null) return null;

        var assets = GetDictionary(pdf, content, "Assets");
        var names = assets is not null ? GetArray(pdf, assets, "Names") : [];
        if (names.Count >= 2)
        {
            name = ArticleThreadLinks.TextString(pdf, names[0]);
            var spec = ResolveDictionary(pdf, names[1]);
            if (spec is not null) return spec;
        }

        var configs = GetArray(pdf, content, "Configurations");
        if (configs.Count > 0)
        {
            var cfg = ResolveDictionary(pdf, configs[0]);
            var insts = cfg is not null ? GetArray(pdf, cfg, "Instances") : [];
            var inst = insts.Count > 0 ? ResolveDictionary(pdf, insts[0]) : null;
            if (inst is not null)
                return GetDictionary(pdf, inst, "Asset");
        }
        return null;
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
        return ModelBounds.FromEdges(0, 0, 100, 100);
    }

    private static int ReadIntOrDefault(PdfDocument pdf, DictionaryToken dict, string key, int fallback) =>
        Resolve(pdf, Get(dict, key)) is NumericToken n ? n.Int : fallback;

    private static byte[] ToPdfSoundStreamBytes(byte[] littleEndianPcm, int bitsPerSample)
    {
        if (bitsPerSample == 8)
        {
            var signed8 = new byte[littleEndianPcm.Length];
            for (int i = 0; i < littleEndianPcm.Length; i++)
                signed8[i] = unchecked((byte)(littleEndianPcm[i] - 128));
            return signed8;
        }

        var be = new byte[littleEndianPcm.Length];
        for (int i = 0; i + 1 < littleEndianPcm.Length; i += 2)
        {
            be[i] = littleEndianPcm[i + 1];
            be[i + 1] = littleEndianPcm[i];
        }
        return be;
    }

    private static byte[] FromPdfSoundStreamBytes(byte[] pdfStream, int bitsPerSample)
    {
        if (bitsPerSample == 8)
        {
            var u8 = new byte[pdfStream.Length];
            for (int i = 0; i < pdfStream.Length; i++)
                u8[i] = unchecked((byte)(pdfStream[i] + 128));
            return u8;
        }

        var le = new byte[pdfStream.Length];
        for (int i = 0; i + 1 < pdfStream.Length; i += 2)
        {
            le[i] = pdfStream[i + 1];
            le[i + 1] = pdfStream[i];
        }
        return le;
    }

    private static bool TryResizePosterToPng(byte[] rawBytes, int width, int height, out byte[] pngBytes)
    {
        pngBytes = [];
        using var bmp = SKBitmap.Decode(rawBytes);
        if (bmp is null) return false;
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var resized = bmp.Resize(info, new SKSamplingOptions(SKFilterMode.Linear));
        if (resized is null) return false;
        using var img = SKImage.FromBitmap(resized);
        using var encoded = img.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded is null) return false;
        pngBytes = encoded.ToArray();
        return true;
    }

    private static SKBitmap EnsureOpaqueRgbBitmap(SKBitmap source)
    {
        var info = new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var copy = new SKBitmap(info);
        using var canvas = new SKCanvas(copy);
        canvas.Clear(SKColors.White);
        using var srcImg = SKImage.FromBitmap(source);
        canvas.DrawImage(srcImg, new SKRect(0, 0, source.Width, source.Height), new SKSamplingOptions(SKFilterMode.Linear));
        return copy;
    }

    private static string GuessMimeType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".mov" => "video/quicktime",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".webm" => "video/webm",
        ".u3d" => "model/u3d",
        ".prc" => "model/prc",
        _ => "application/octet-stream"
    };

    private static string PdfNameFromMime(string mime)
    {
        var clean = InvalidNameCharsRegex().Replace(mime.Trim(), "#2F");
        return string.IsNullOrWhiteSpace(clean) ? "/application#2Foctet-stream" : "/" + clean.Replace("/", "#2F");
    }

    private static string SanitizePdfName(string name)
    {
        var clean = Regex.Replace(name.Trim(), @"[^A-Za-z0-9]", "");
        return string.IsNullOrEmpty(clean) ? "Video" : clean;
    }

    private static string Truncate(string text, int maxLen) =>
        text.Length <= maxLen ? text : text[..(maxLen - 1)] + "…";

    [GeneratedRegex(@"[^A-Za-z0-9/+\-.]")]
    private static partial Regex InvalidNameCharsRegex();
}
