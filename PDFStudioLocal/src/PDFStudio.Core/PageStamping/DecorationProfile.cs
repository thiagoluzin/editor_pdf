using System.Text.Json;
using System.Text.Json.Serialization;

namespace PDFStudio.Core.PageStamping;

public sealed record DecorationProfile([property: JsonRequired] string Header, [property: JsonRequired] string Footer,
    [property: JsonRequired] string Watermark, [property: JsonRequired] bool ReserveSpace)
{
    [JsonRequired] public int Version { get; init; } = 1;

    public static DecorationProfile Load(string path)
    {
        using var file = File.OpenRead(path);
        var profile = JsonSerializer.Deserialize<DecorationProfile>(file);
        if (profile is not { Version: 1, Header: not null, Footer: not null, Watermark: not null })
            throw new InvalidDataException("O arquivo não contém um perfil de cabeçalho, rodapé e marca d'água compatível.");
        return profile;
    }

    public void Save(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".pdfperfil", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use a extensão .pdfperfil para o perfil.");
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".perfil-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, this);
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
}
