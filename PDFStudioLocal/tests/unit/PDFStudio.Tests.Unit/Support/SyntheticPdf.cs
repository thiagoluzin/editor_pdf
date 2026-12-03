using System.Text;

namespace PDFStudio.Tests.Unit.Support;

/// <summary>
/// PDFs minimos, escritos <b>byte a byte</b>: com imagem XObject, com imagem
/// dentro de Form XObject, em branco, e com texto em posicao conhecida.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que nao usar o corpus.</b> As tres imagens do corpus sao sinteticas e
/// <b>sem filtro</b> (bytes crus), e nenhum PDF real do corpus tem imagem. Os
/// caminhos que a S14b precisa exercitar — <c>/DCTDecode</c>, imagem dentro de
/// Form XObject, pagina realmente vazia — nao tem amostra versionada. Montar o
/// PDF aqui e a unica saida honesta; a lacuna fica registrada em
/// <c>PENDENCIAS.md</c> em vez de se inventar corpus.
/// </para>
/// <para>
/// <b>Escrito a mao porque os dados binarios nao passam por encoding de
/// texto.</b> Um JPEG tem bytes acima de 0x7F; montar isso por concatenacao de
/// string corromperia os dados em silencio.
/// </para>
/// <para>
/// <b>Um so escritor, de proposito.</b> Este helper mora no <c>Support</c> e e
/// usado por mais de uma classe de teste: duas copias do mesmo escritor de PDF
/// divergem com o tempo, e um teste que passa por causa da copia errada nao
/// prova nada. A parte de <b>texto</b> fica em <c>SyntheticPdf.Text.cs</c>, na
/// mesma classe <c>partial</c>, para nao nascer um segundo <c>Write</c>.
/// </para>
/// </remarks>
internal static partial class SyntheticPdf
{
    public static void WriteWithAttachment(string path, long attachmentBytes)
    {
        using var file = File.Create(path);
        var offsets = new List<long> { 0 };
        void Write(string value) => file.Write(Encoding.ASCII.GetBytes(value));
        void Object(string value)
        {
            offsets.Add(file.Position);
            Write($"{offsets.Count - 1} 0 obj\n{value}\nendobj\n");
        }

        Write("%PDF-1.7\n");
        Object("<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(anexo.bin) 6 0 R] >> >> >>");
        Object("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Object("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>");
        Object("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        const string contents = "BT /F1 12 Tf 40 70 Td (Contrato) Tj ET";
        Object($"<< /Length {contents.Length} >>\nstream\n{contents}\nendstream");
        Object("<< /Type /Filespec /F (anexo.bin) /EF << /F 7 0 R >> >>");
        offsets.Add(file.Position);
        Write($"7 0 obj\n<< /Type /EmbeddedFile /Length {attachmentBytes} >>\nstream\n");
        file.Seek(attachmentBytes, SeekOrigin.Current);
        Write("\nendstream\nendobj\n");
        long xref = file.Position;
        Write("xref\n0 8\n0000000000 65535 f \n");
        foreach (long offset in offsets.Skip(1))
            Write(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture) + " 00000 n \n");
        Write($"trailer\n<< /Size 8 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }

    /// <summary>Content stream padrao: desenha <c>/Im1</c> no quadrado 100x50 em (20,30).</summary>
    public const string DefaultPageContent = "q 100 0 0 50 20 30 cm /Im1 Do Q";

    /// <summary>
    /// Pagina unica <b>em branco</b>: sem <c>/XObject</c> e com content stream
    /// vazio.
    /// </summary>
    /// <remarks>
    /// <b>Existe para as medicoes de tinta.</b> Medir "a imagem apareceu na
    /// caixa" so e conclusivo se o resto da pagina nao tiver nada que possa cair
    /// dentro da sonda — num arquivo do corpus ha texto e vetores em posicao
    /// desconhecida, e um vermelho medido dentro da caixa poderia vir deles.
    /// Nenhum PDF do corpus tem pagina realmente sem conteudo, entao ela e
    /// montada aqui.
    /// </remarks>
    public static byte[] BuildBlankPage(int width = 400, int height = 600) =>
        Write(
            [
                (1, Latin1("<< /Type /Catalog /Pages 2 0 R >>")),
                (2, Latin1("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3, Latin1(
                    $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] " +
                    "/Resources << >> /Contents 4 0 R >>")),
                (4, Stream("<< /Length 1 >>", Latin1(" "))),
            ]);

    /// <summary>
    /// Dicionario de imagem RGB com <c>/DCTDecode</c>.
    /// </summary>
    /// <remarks>
    /// O <c>/Length</c> e acrescentado por <see cref="Build"/> — declarar aqui um
    /// tamanho que nao casa com os bytes e exatamente o defeito que os testes de
    /// recusa precisam reproduzir, entao o caminho normal nao deve permitir
    /// esquecer.
    /// </remarks>
    public static string JpegDict(int width, int height) =>
        $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} " +
        "/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode >>";

    /// <summary>Dicionario de imagem RGB sem filtro (bytes crus).</summary>
    public static string RawRgbDict(int width, int height) =>
        $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} " +
        "/ColorSpace /DeviceRGB /BitsPerComponent 8 >>";

    /// <summary>JPEG real, gerado com o Skia (bytes validos, com marcador SOF).</summary>
    public static byte[] MakeJpeg(int width, int height)
    {
        using var bitmap = new SkiaSharp.SKBitmap(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, new SkiaSharp.SKColor(
                    (byte)(30 + (x * 200 / width)),
                    (byte)(60 + (y * 150 / height)),
                    200));
            }
        }

        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    /// <summary>
    /// PNG opaco de <b>cor solida</b>.
    /// </summary>
    /// <remarks>
    /// <b>Cor solida existe para a medicao de tinta.</b> Medir "a imagem apareceu
    /// na caixa" com um gradiente mede a media de um degrade; com vermelho puro,
    /// contar os pixels inequivocamente vermelhos da um numero que so muda se a
    /// imagem nao estiver ali. E <c>Rgb888x</c> + <c>Opaque</c> de proposito: o
    /// PNG sai sem canal alfa e por isso nao cai na recusa de alfa.
    /// </remarks>
    public static byte[] MakeSolidPng(int width, int height, SkiaSharp.SKColor color)
    {
        var info = new SkiaSharp.SKImageInfo(
            width, height, SkiaSharp.SKColorType.Rgb888x, SkiaSharp.SKAlphaType.Opaque);

        using var bitmap = new SkiaSharp.SKBitmap(info);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, color);
            }
        }

        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>
    /// Pagina unica que desenha a imagem no proprio content stream.
    /// </summary>
    /// <param name="imageData">Bytes do stream da imagem (JPEG, ou pixels crus).</param>
    /// <param name="imageDict">Dicionario da imagem, terminando em <c>&gt;&gt;</c>.</param>
    /// <param name="pageContent">Content stream da pagina.</param>
    /// <param name="rotation">
    /// <c>/Rotate</c> declarado na pagina (S20a). Zero omite a chave, como antes.
    /// </param>
    /// <remarks>
    /// <b>Por que a rotacao entra aqui (S20a).</b> O corpus nao tem <b>nenhum</b>
    /// arquivo com imagem <i>e</i> <c>/Rotate</c> (gap registrado pela S14c), e a
    /// correcao da S20a precisa provar, num arquivo de verdade, que o valor que o
    /// analisador le e o mesmo que o planejador recusa. Montar um segundo escritor
    /// de PDF so para isso contrariaria a razao de este arquivo existir.
    /// </remarks>
    public static byte[] Build(
        byte[] imageData,
        string imageDict,
        string pageContent,
        int rotation = 0) =>
        Assemble(
            pageBody: "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] " +
                      Rotate(rotation) +
                      "/Resources << /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>",
            pageContent: pageContent,
            imageData: imageData,
            imageDict: imageDict,
            form: null);

    /// <summary><c>/Rotate</c> como o PDF o declara — ou nada, quando e zero.</summary>
    /// <remarks>
    /// <b>Ausente e diferente de <c>/Rotate 0</c>.</b> Escrever a chave com zero
    /// mudaria o arquivo de todo teste que usa <see cref="Build"/>; a suite
    /// inteira passaria a exercitar um PDF com <c>/Rotate</c> declarado, que nao e
    /// o que os testes da S14b querem medir.
    /// </remarks>
    private static string Rotate(int rotation) => rotation == 0 ? string.Empty : $"/Rotate {rotation} ";

    /// <summary>
    /// Pagina que invoca um Form XObject; a imagem e desenhada <b>dentro</b> dele.
    /// </summary>
    /// <remarks>
    /// <b>Este e o caso que a S14b tem de recusar.</b> O <c>Do</c> fica no stream
    /// do Form, que e compartilhado por todas as paginas que o invocam: editar ali
    /// muda todas. Sem esta fixture o caminho de recusa ficaria sem teste — e
    /// "recusa sem teste" e indistinguivel de "recusa que nao existe".
    /// </remarks>
    public static byte[] BuildWithFormImage(byte[] imageData, string imageDict) =>
        Assemble(
            pageBody: "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] " +
                      "/Resources << /XObject << /Fm1 6 0 R >> >> /Contents 4 0 R >>",
            pageContent: "q 300 0 0 400 0 0 cm /Fm1 Do Q",
            imageData: imageData,
            imageDict: imageDict,
            form: DefaultPageContent);

    /// <summary>
    /// Pagina com imagem <b>e</b> texto, para o fluxo de legenda da S21.
    /// </summary>
    /// <remarks>
    /// <b>Existe porque legenda sem imagem nao existe.</b> O <see cref="Build"/>
    /// nao declara <c>/Font</c> nos recursos, e sem fonte nao ha como escrever a
    /// legenda; o objeto 7 entra so para isso. O corpo da pagina continua vindo
    /// do chamador, que decide onde a imagem e onde o texto ficam.
    /// </remarks>
    public static byte[] BuildWithImageAndText(byte[] imageData, string imageDict, string pageContent) =>
        Assemble(
            pageBody: "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] " +
                      "/Resources << /XObject << /Im1 5 0 R >> /Font << /F1 7 0 R >> >> /Contents 4 0 R >>",
            pageContent: pageContent,
            imageData: imageData,
            imageDict: imageDict,
            form: null,
            extra: (7, Latin1(
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")));

    private static byte[] Assemble(
        string pageBody,
        string pageContent,
        byte[] imageData,
        string imageDict,
        string? form,
        (int Num, byte[] Body)? extra = null)
    {
        var content = Latin1(pageContent);
        var bodies = new List<(int Num, byte[] Body)>
        {
            (1, Latin1("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, Latin1("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3, Latin1(pageBody)),
            (4, Stream($"<< /Length {content.Length} >>", content)),
            (5, Stream(WithLength(imageDict, imageData.Length), imageData)),
        };

        if (form is not null)
        {
            var formBytes = Latin1(form);
            var formDict =
                "<< /Type /XObject /Subtype /Form /FormType 1 /BBox [0 0 300 400] " +
                "/Resources << /XObject << /Im1 5 0 R >> >> " +
                $"/Length {formBytes.Length} >>";
            bodies.Add((6, Stream(formDict, formBytes)));
        }

        if (extra is not null)
        {
            bodies.Add(extra.Value);
        }

        return Write(bodies);
    }

    /// <summary>
    /// <c>/Length</c> e obrigatorio num stream: sem ele o leitor nao sabe onde os
    /// dados terminam e simplesmente <b>nao ve a imagem</b> (0 imagens, sem erro
    /// de sintaxe — foi o que aconteceu na primeira execucao dos testes de
    /// extracao).
    /// </summary>
    private static string WithLength(string imageDict, int length)
    {
        if (!imageDict.EndsWith(">>", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"O dicionario da imagem tem de terminar em \">>\": {imageDict}", nameof(imageDict));
        }

        return imageDict[..^2] + $" /Length {length} >>";
    }

    private static byte[] Stream(string dictionary, byte[] data) =>
        Concat(Latin1($"{dictionary}\nstream\n"), data, Latin1("\nendstream"));

    internal static byte[] Write(List<(int Num, byte[] Body)> bodies, string version = "1.7")
    {
        var count = bodies.Max(b => b.Num) + 1;

        using var ms = new MemoryStream();
        ms.Write(Latin1($"%PDF-{version}\n"));

        var offsets = new List<(int Num, long Off)>();
        foreach (var (num, body) in bodies.OrderBy(b => b.Num))
        {
            offsets.Add((num, ms.Position));
            ms.Write(Latin1($"{num} 0 obj\n"));
            ms.Write(body);
            ms.Write(Latin1("\nendobj\n"));
        }

        var xrefOffset = ms.Position;
        var xref = new StringBuilder();
        xref.Append("xref\n0 ").Append(count).Append('\n');
        xref.Append("0000000000 65535 f \n");

        for (var i = 1; i < count; i++)
        {
            var match = offsets.FirstOrDefault(o => o.Num == i);
            xref.Append(match.Num == 0
                ? "0000000000 65535 f \n"
                : $"{match.Off:D10} 00000 n \n");
        }

        xref.Append("trailer\n<< /Size ").Append(count).Append(" /Root 1 0 R >>\nstartxref\n")
            .Append(xrefOffset).Append("\n%%EOF\n");
        ms.Write(Latin1(xref.ToString()));
        return ms.ToArray();
    }

    private static byte[] Latin1(string s) => Encoding.Latin1.GetBytes(s);

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var at = 0;
        foreach (var part in parts)
        {
            Array.Copy(part, 0, result, at, part.Length);
            at += part.Length;
        }

        return result;
    }
}
