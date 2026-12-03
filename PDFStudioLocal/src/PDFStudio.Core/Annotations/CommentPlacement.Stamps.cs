using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Annotations;

public sealed partial class CommentPlacement
{
    private static string AddForm(JsonObject patch,Func<string> reserve,JsonObject dictionary,string content)
    {
        string id = reserve();
        dictionary["/Type"] = "/XObject";
        dictionary["/Subtype"] = "/Form";
        patch["obj:"+id] = new JsonObject { ["stream"] = new JsonObject { ["dict"]=dictionary,
            ["data"]=Convert.ToBase64String(Encoding.ASCII.GetBytes(content)) } };
        return id;
    }

    private JsonObject DefaultStampAppearance(JsonObject stamp,JsonObject patch,Func<string> reserve)
    {
        var appearance = _pdf.Resolve(stamp["/AP"])?.DeepClone().AsObject() ?? new();
        string name = ((string?)_pdf.Resolve(stamp["/Name"]) ?? "/Draft").TrimStart('/');
        if (name.Length == 0) name = "Draft";
        double width = Math.Max(48,name.Length*10+12);
        var font = new JsonObject { ["/Type"]="/Font", ["/Subtype"]="/Type1", ["/BaseFont"]="/Helvetica-Bold" };
        var resources = new JsonObject { ["/Font"]=new JsonObject { ["/F"]=font } };
        string hex = Convert.ToHexString(Encoding.Latin1.GetBytes(name));
        appearance["/N"] = AddForm(patch,reserve,new JsonObject { ["/BBox"]=new JsonArray(0d,0d,width,24d), ["/Resources"]=resources },
            FormattableString.Invariant($"0.7 0 0 RG 0.7 0 0 rg 1.5 w 1 1 {width-2} 22 re S BT /F 14 Tf 5 6 Td <{hex}> Tj ET"));
        return appearance;
    }

    private void RotateStamp(JsonObject stamp,double clockwise,JsonObject patch,Func<string> reserve)
    {
        // Rotate the artwork at full strength before reapplying its overall opacity.
        double? opacity = RestoreStampArtwork(stamp) ? N(stamp["/CA"]) : null;
        var rect = Rect(stamp)!.Value;
        var appearances = _pdf.Resolve(stamp["/AP"])?["/N"] == null
            ? DefaultStampAppearance(stamp,patch,reserve) : _pdf.Resolve(stamp["/AP"])!.DeepClone().AsObject();
        double width=rect.Width, height=rect.Height;
        if (_pdf.Resolve(stamp["/PDFStudioStampFrame"]) is JsonObject stored &&
            JsonNode.DeepEquals(stored["/Applied"],appearances) && stored["/Original"] is JsonObject original &&
            stored["/Size"] is JsonArray { Count:4 } s && stored["/Angle"] is JsonValue previous &&
            previous.TryGetValue<double>(out var angle) && s.All(n => n is JsonValue v && v.TryGetValue<double>(out var d) && d>0 && double.IsFinite(d)) &&
            Math.Abs(N(s[2])-width)<0.001 && Math.Abs(N(s[3])-height)<0.001)
        {
            width=N(s[0]); height=N(s[1]); clockwise+=angle;
            appearances = original.DeepClone().AsObject();
        }
        clockwise = Math.IEEERemainder(clockwise,360);
        var rotation = ModelMatrix.Rotation(-clockwise*Math.PI/180);
        var bounds = rotation.TransformBounds(new(-width/2,-height/2,width,height)).Offset(rect.CenterX,rect.CenterY);
        var originalFaces = appearances.DeepClone();
        var wrapped = new Dictionary<string,string>();
        if (Math.Abs(clockwise)>0.000001)
        {
            WrapFaces(appearances,patch,Wrap);
            stamp["/PDFStudioStampFrame"] = new JsonObject { ["/Size"]=new JsonArray(width,height,bounds.Width,bounds.Height),
                ["/Angle"]=clockwise, ["/Original"]=originalFaces, ["/Applied"]=appearances.DeepClone() };
        }
        else stamp.Remove("/PDFStudioStampFrame");
        stamp["/AP"] = appearances;
        stamp["/Rect"] = new JsonArray(bounds.Left,bounds.Bottom,bounds.Right,bounds.Top);
        if (opacity.HasValue) SetStampOpacity(stamp,opacity.Value,patch,reserve);

        JsonNode Definition(string id) => patch["obj:"+id] ?? _pdf.Entry(id);
        string Wrap(string source)
        {
            if (wrapped.TryGetValue(source,out var result)) return result;
            var sourceDict = Definition(source)["stream"]!["dict"]!;
            var sourceBox = AppearanceBox(sourceDict);
            var fit = ModelMatrix.Translation(-sourceBox.Left,-sourceBox.Bottom)
                .Multiply(ModelMatrix.Scaling(width/sourceBox.Width,height/sourceBox.Height));
            var dict = new JsonObject { ["/BBox"]=new JsonArray(0,0,width,height),
                ["/Matrix"]=new JsonArray(rotation.A,rotation.B,rotation.C,rotation.D,0,0),
                ["/Resources"]=new JsonObject { ["/XObject"]=new JsonObject { ["/Stamp"]=source } } };
            result = AddForm(patch,reserve,dict,FormattableString.Invariant(
                $"q {fit.A:0.############} 0 0 {fit.D:0.############} {fit.E:0.############} {fit.F:0.############} cm /Stamp Do Q"));
            wrapped[source] = result;
            return result;
        }
    }

    private ModelBounds AppearanceBox(JsonNode dict)
    {
        var bbox = _pdf.Resolve(dict["/BBox"])!.AsArray();
        var box = ModelBounds.FromEdges(N(bbox[0]),N(bbox[1]),N(bbox[2]),N(bbox[3]));
        if (_pdf.Resolve(dict["/Matrix"]) is JsonArray m)
            box = new ModelMatrix(N(m[0]),N(m[1]),N(m[2]),N(m[3]),N(m[4]),N(m[5])).TransformBounds(box);
        return !box.IsEmpty ? box : throw new InvalidDataException("O desenho do carimbo tem dimensões inválidas.");
    }

    private void WrapFaces(JsonObject appearances,JsonObject patch,Func<string,string> wrap)
    {
        foreach (string key in new[]{"/N","/R","/D"})
        {
            if (appearances[key] is not { } face) continue;
            var id = QpdfInventory.Reference(face);
            if (id != null && (patch["obj:"+id] ?? _pdf.Entry(id))["stream"] != null) appearances[key] = wrap(id);
            else
            {
                var options = _pdf.Resolve(face)!.AsObject();
                var states = new JsonObject();
                foreach (var (state,stream) in options) states[state] = wrap((string)stream!);
                appearances[key] = states;
            }
        }
    }

    private bool RestoreStampArtwork(JsonObject stamp)
    {
        if (_pdf.Resolve(stamp["/PDFStudioStampOpacity"]) is not JsonObject stored ||
            !JsonNode.DeepEquals(stored["/Applied"], _pdf.Resolve(stamp["/AP"])) ||
            stored["/Original"] is not JsonObject original) return false;
        stamp["/AP"] = original.DeepClone();
        stamp.Remove("/PDFStudioStampOpacity");
        return true;
    }

    internal void WriteStampOpacity(int index,double opacity,string output,CancellationToken token)
    {
        if (QpdfInventory.Reference(_annotations[index]) is not { } id) throw new InvalidDataException("Carimbo sem referência.");
        var stamp = _pdf.Dictionary(id).DeepClone().AsObject();
        if ((string?)stamp["/Subtype"] != "/Stamp" || (((int?)_pdf.Resolve(stamp["/F"]) ?? 0) & (64|128|512)) != 0)
            throw new InvalidOperationException("O carimbo não permite esta alteração.");
        var patch = new JsonObject();
        int number = _pdf.Maximum;
        string Reserve() => FormattableString.Invariant($"{checked(++number)} 0 R");
        if (!RestoreStampArtwork(stamp) && _pdf.Resolve(stamp["/CA"]) is JsonValue alpha &&
            alpha.TryGetValue<double>(out var previous) && previous is >= 0 and < 1 &&
            _pdf.Resolve(stamp["/AP"]) is JsonObject existing)
        {
            var faces = existing.DeepClone().AsObject();
            WrapFaces(faces,patch,source => NormalizeNativeStampInk(source,previous,patch,Reserve,token));
            stamp["/AP"] = faces;
        }
        SetStampOpacity(stamp,opacity,patch,Reserve);
        patch["obj:"+id] = new JsonObject { ["value"] = stamp };
        WritePatch(patch,output,token,check:true,minimumVersion:"1.4");
    }

    // Earlier PDF Studio stamps saved the overall opacity in the appearance's first /Ink gs.
    // Clone that form before replacing its global alpha so a second stamp sharing it keeps its paint.
    private string NormalizeNativeStampInk(string source,double previous,JsonObject patch,Func<string> reserve,CancellationToken token)
    {
        var dict = _pdf.Entry(source)["stream"]!["dict"]!;
        if (_pdf.Resolve(dict["/Resources"]) is not JsonObject resources ||
            _pdf.Resolve(resources["/ExtGState"]) is not JsonObject { Count: 1 } states ||
            _pdf.Resolve(states["/Ink"]) is not JsonObject ink ||
            (double?)_pdf.Resolve(ink["/CA"]) != previous || (double?)_pdf.Resolve(ink["/ca"]) != previous) return source;
        string selector = source[..^2].Replace(' ', ',');
        var read = new QpdfTool().Run(["--json-output","--json-object=" + selector,"--decode-level=generalized","--json-stream-data=inline",_pdf.Path],token);
        if (!read.Success) throw new InvalidDataException(read.StandardError);
        var entry = JsonNode.Parse(read.StandardOutput)!["qpdf"]![1]!["obj:"+source]!.DeepClone();
        var stream = entry["stream"]!;
        var bytes = Convert.FromBase64String((string)stream["data"]!);
        if (!bytes.AsSpan().StartsWith("/Ink gs\n"u8)) return source;
        var opaque = ink.DeepClone().AsObject();
        opaque["/CA"] = 1;
        opaque["/ca"] = 1;
        var localResources = resources.DeepClone().AsObject();
        localResources["/ExtGState"] = new JsonObject { ["/Ink"]=opaque };
        stream["dict"]!["/Resources"] = localResources;
        string id = reserve();
        patch["obj:"+id] = entry;
        return id;
    }

    private void SetStampOpacity(JsonObject stamp,double opacity,JsonObject patch,Func<string> reserve)
    {
        var faces = _pdf.Resolve(stamp["/AP"])?.DeepClone().AsObject();
        if (faces?["/N"] == null) faces = DefaultStampAppearance(stamp,patch,reserve);
        stamp["/CA"] = opacity;
        if (opacity == 1) { stamp["/AP"] = faces; return; }
        var original = faces.DeepClone();
        var wrapped = new Dictionary<string,string>();
        WrapFaces(faces,patch,Wrap);
        stamp["/PDFStudioStampOpacity"] = new JsonObject { ["/Original"]=original, ["/Applied"]=faces.DeepClone() };
        stamp["/AP"] = faces;
        string Wrap(string source)
        {
            if (wrapped.TryGetValue(source,out var found)) return found;
            var box = AppearanceBox((patch["obj:"+source] ?? _pdf.Entry(source))["stream"]!["dict"]!);
            var bounds = new JsonArray(box.Left,box.Bottom,box.Right,box.Top);
            JsonObject Resources(string id) => new() { ["/XObject"]=new JsonObject { ["/Art"]=id } };
            // Composite the whole face once, retaining transparency between its own painted marks.
            var group = AddForm(patch,reserve,new() { ["/BBox"]=bounds.DeepClone(), ["/Resources"]=Resources(source),
                ["/Group"]=new JsonObject { ["/S"]="/Transparency", ["/I"]=true } }, "/Art Do");
            var resources = Resources(group);
            resources["/ExtGState"] = new JsonObject { ["/Opacity"]=new JsonObject { ["/ca"]=opacity, ["/CA"]=opacity } };
            return wrapped[source] = AddForm(patch,reserve,new() { ["/BBox"]=bounds, ["/Resources"]=resources }, "q /Opacity gs /Art Do Q");
        }
    }
}
