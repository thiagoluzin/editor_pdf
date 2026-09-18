using System.Security.Cryptography;
using System.Text;

namespace PDFStudio.Core.Pdf;

/// <summary>
/// Identidade de um arquivo para fins de cache.
/// </summary>
/// <remarks>
/// <para>
/// A S05 pede "hash do arquivo + indice da pagina + revisao" como chave do cache
/// de miniaturas. Hash do <b>conteudo</b> inteiro seria o ideal, mas custa ler o
/// arquivo todo: num scan de 200 MB a abertura passaria a demorar segundos —
/// exatamente o que o cache existe para evitar.
/// </para>
/// <para>
/// Usamos entao uma <b>revisao forte</b>: caminho + tamanho + data de gravacao.
/// Qualquer regravacao muda o tamanho ou a data, e portanto invalida o cache.
/// Copiar o arquivo para outro lugar gera outra chave, o que e correto: e outro
/// documento.
/// </para>
/// </remarks>
public static class DocumentFingerprint
{
    /// <summary>
    /// Chave curta (16 hex) e estavel para o arquivo.
    /// </summary>
    public static string Compute(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var info = new FileInfo(path);
        var material = string.Concat(
            info.FullName, "|",
            info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), "|",
            info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));

        // 8 bytes bastam: o risco aqui e colisao entre dois documentos do
        // usuario, nao ataque deliberado.
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }
}
