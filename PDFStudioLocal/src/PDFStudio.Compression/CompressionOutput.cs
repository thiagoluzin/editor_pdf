namespace PDFStudio.Compression;

/// <summary>
/// O nome do arquivo comprimido.
/// </summary>
/// <remarks>
/// <para>
/// <b>Existe por segurança, não por estética.</b> A compressão grava num
/// arquivo <i>novo</i> — o original nunca é tocado. O nome sugerido é o que o
/// usuário aceita sem ler; se ele fosse o do próprio original, o "Salvar como"
/// viraria uma sobrescrita silenciosa do documento de origem, que é exatamente
/// o que a operação promete não fazer.
/// </para>
/// <para>
/// <b>E por que o sufixo não é uma constante solta na tela.</b> A tela Lote
/// grava a saída da compressão com o mesmo sufixo. Dois lugares nomeando o
/// mesmo arquivo divergem com o tempo, e o usuário passaria a receber
/// <c>doc-comprimido.pdf</c> por um caminho e <c>doc-otimizado.pdf</c> pelo
/// outro sem nada acusar. O sufixo fica aqui, e um teste prende os dois.
/// </para>
/// </remarks>
public static class CompressionOutput
{
    /// <summary>O sufixo que separa a saída do original.</summary>
    /// <remarks>
    /// O mesmo que <c>BatchCatalog</c> usa para a operação de comprimir. Não é
    /// coincidência: é a mesma operação e o mesmo usuário.
    /// </remarks>
    public const string Sufixo = "-comprimido";

    /// <summary>
    /// O caminho sugerido para a saída: <b>ao lado</b> do original, com o sufixo.
    /// </summary>
    /// <remarks>
    /// O sufixo entra no <b>nome</b> do arquivo, nunca na pasta: mandar a saída
    /// para outro diretório faria o usuário perder o arquivo de vista logo
    /// depois de criá-lo.
    /// </remarks>
    public static string SugerirCaminho(string origem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(origem);

        var pasta = Path.GetDirectoryName(origem) ?? string.Empty;
        var nome = Path.GetFileNameWithoutExtension(origem) + Sufixo + Path.GetExtension(origem);
        return Path.Combine(pasta, nome);
    }
}
