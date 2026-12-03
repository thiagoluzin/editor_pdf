using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace PDFStudio.Core.Security;

public sealed record DirectoryRecipient(
    string CommonName,
    string Email,
    string? Organization,
    X509Certificate2 Certificate);

public sealed record LdapUriInfo(
    string Host,
    int Port,
    string BaseDn,
    string? Filter);

public interface IRecipientDirectoryClient
{
    IReadOnlyList<DirectoryRecipient> Search(string query);
}

public static class LdapSearchUriParser
{
    public static LdapUriInfo Parse(string ldapUrl)
    {
        if (!Uri.TryCreate(ldapUrl?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != "ldap" && uri.Scheme != "ldaps"))
        {
            throw new ArgumentException("Informe uma URL ldap:// ou ldaps:// válida.", nameof(ldapUrl));
        }

        int port = uri.IsDefaultPort ? (uri.Scheme == "ldaps" ? 636 : 389) : uri.Port;
        var baseDn = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        var query = uri.Query.TrimStart('?');
        string? filter = null;
        if (!string.IsNullOrEmpty(query))
        {
            var parts = query.Split('?');
            if (parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]))
                filter = Uri.UnescapeDataString(parts[2]);
        }
        return new LdapUriInfo(uri.Host, port, baseDn, filter);
    }
}

/// <summary>
/// Diretório offline de destinatários baseado em arquivos LDIF (RFC 2849) com suporte a filtros LDAP simples.
/// </summary>
public sealed class LdifRecipientDirectory : IRecipientDirectoryClient
{
    private readonly List<DirectoryRecipient> _entries = [];

    public IReadOnlyList<DirectoryRecipient> Entries => _entries;

    public static LdifRecipientDirectory FromFile(string path) =>
        Parse(File.ReadAllText(Path.GetFullPath(path), Encoding.UTF8));

    public static LdifRecipientDirectory Parse(string ldifContent)
    {
        ArgumentNullException.ThrowIfNull(ldifContent);
        var dir = new LdifRecipientDirectory();

        var unfolded = new List<string>();
        foreach (var rawLine in ldifContent.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            if (rawLine.StartsWith(' ') && unfolded.Count > 0)
                unfolded[^1] += rawLine[1..];
            else
                unfolded.Add(rawLine);
        }

        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void FlushEntry()
        {
            if (attrs.Count == 0) return;
            if (attrs.TryGetValue("userCertificate;binary", out var b64) ||
                attrs.TryGetValue("userCertificate", out b64))
            {
                try
                {
                    var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(b64.Trim()));
                    var cn = attrs.GetValueOrDefault("cn") ?? cert.GetNameInfo(X509NameType.SimpleName, false);
                    var mail = attrs.GetValueOrDefault("mail") ?? cert.GetNameInfo(X509NameType.EmailName, false);
                    var org = attrs.GetValueOrDefault("o");
                    dir._entries.Add(new DirectoryRecipient(cn, mail, org, cert));
                }
                catch (Exception ex) when (ex is FormatException or CryptographicException)
                {
                }
            }
            attrs.Clear();
        }

        foreach (var line in unfolded)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                FlushEntry();
                continue;
            }
            if (line.StartsWith('#')) continue;

            int dblColon = line.IndexOf("::", StringComparison.Ordinal);
            int singleColon = line.IndexOf(':');
            if (dblColon > 0)
            {
                var key = line[..dblColon].Trim();
                var val = line[(dblColon + 2)..].Trim();
                if (string.Equals(key, "userCertificate", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(key, "userCertificate;binary", StringComparison.OrdinalIgnoreCase))
                {
                    attrs[key] = val;
                }
                else
                {
                    try { attrs[key] = Encoding.UTF8.GetString(Convert.FromBase64String(val)); }
                    catch (FormatException) { attrs[key] = val; }
                }
            }
            else if (singleColon > 0)
            {
                var key = line[..singleColon].Trim();
                var val = line[(singleColon + 1)..].Trim();
                attrs[key] = val;
            }
        }

        FlushEntry();
        return dir;
    }

    public IReadOnlyList<DirectoryRecipient> Search(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return _entries;

        var trimmed = query.Trim();
        if (trimmed.StartsWith('(') && trimmed.EndsWith(')') && trimmed.Contains('='))
        {
            var inner = trimmed[1..^1];
            int eq = inner.IndexOf('=');
            var attr = inner[..eq].Trim().ToLowerInvariant();
            var pattern = inner[(eq + 1)..].Trim();
            return _entries.Where(e => MatchesLdapWildcard(attr switch
            {
                "cn" => e.CommonName,
                "mail" => e.Email,
                "o" => e.Organization ?? "",
                _ => $"{e.CommonName} {e.Email} {e.Organization}"
            }, pattern)).ToArray();
        }

        return _entries.Where(e =>
            e.CommonName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
            e.Email.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(e.Organization) && e.Organization.Contains(trimmed, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    private static bool MatchesLdapWildcard(string value, string pattern)
    {
        if (pattern == "*") return true;
        var clean = pattern.Replace("*", "", StringComparison.Ordinal);
        if (pattern.StartsWith('*') && pattern.EndsWith('*'))
            return value.Contains(clean, StringComparison.OrdinalIgnoreCase);
        if (pattern.StartsWith('*'))
            return value.EndsWith(clean, StringComparison.OrdinalIgnoreCase);
        if (pattern.EndsWith('*'))
            return value.StartsWith(clean, StringComparison.OrdinalIgnoreCase);
        return string.Equals(value, pattern, StringComparison.OrdinalIgnoreCase);
    }
}
