using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PDFStudio.Analysis;

public sealed class PrintProfileFile
{
    private sealed record EditLock(byte[] Salt, byte[] Verifier, byte[] RulesDigest);
    private sealed record Package(int FormatVersion, PrintInspectionProfile Rules, EditLock Lock);
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly EditLock? _lock;
    private readonly string? _authorizedRevision;
    public PrintInspectionProfile Rules { get; }
    public bool IsLocked => _lock != null;

    public PrintProfileFile(PrintInspectionProfile rules) : this(rules,null,null) { }
    private PrintProfileFile(PrintInspectionProfile rules,EditLock? editLock,string? authorizedRevision)
    {
        rules.Validate();
        Rules = rules;
        _lock = editLock;
        _authorizedRevision = authorizedRevision;
    }

    private static byte[] Digest(PrintInspectionProfile rules) => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rules));
    private static byte[] Derive(string password,byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password,salt,600_000,HashAlgorithmName.SHA256,32);

    public PrintProfileFile WithRules(PrintInspectionProfile rules)
    {
        if (rules == Rules) return this;
        if (IsLocked) throw new InvalidOperationException("Desbloqueie o perfil para alterar as regras.");
        return new(rules,null,_authorizedRevision);
    }

    public PrintProfileFile Lock(string password)
    {
        if (IsLocked) throw new InvalidOperationException("O perfil já está bloqueado.");
        if (string.IsNullOrWhiteSpace(password)) throw new ArgumentException("Digite uma senha para bloquear o perfil.");
        var salt = RandomNumberGenerator.GetBytes(16);
        return new(Rules,new(salt,Derive(password,salt),Digest(Rules)),_authorizedRevision);
    }

    public PrintProfileFile Unlock(string password)
    {
        if (_lock == null) return this;
        var key = Derive(password,_lock.Salt);
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(key,_lock.Verifier))
                throw new InvalidOperationException("Senha incorreta. O perfil continua bloqueado.");
            return new(Rules,null,Revision());
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private byte[] Encode() => _lock == null ? JsonSerializer.SerializeToUtf8Bytes(Rules,Format) :
        JsonSerializer.SerializeToUtf8Bytes(new Package(2,Rules,_lock),Format);
    public string Revision() => Convert.ToHexString(SHA256.HashData(Encode()));

    public static PrintProfileFile Open(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > 1024*1024) throw new InvalidDataException("O arquivo excede o tamanho de um perfil de impressão.");
        using var reader = new StreamReader(input,Encoding.UTF8,detectEncodingFromByteOrderMarks:true);
        using var json = JsonDocument.Parse(reader.ReadToEnd());
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Perfil de impressão inválido.");
        if (!root.TryGetProperty("Lock",out _))
            return new(root.Deserialize<PrintInspectionProfile>(Format) ?? throw new InvalidDataException("Perfil vazio."));
        var p = root.Deserialize<Package>(Format);
        if (p is not { FormatVersion:2, Rules:not null, Lock:{ Salt.Length:16, Verifier.Length:32, RulesDigest.Length:32 } } ||
            !CryptographicOperations.FixedTimeEquals(Digest(p.Rules),p.Lock.RulesDigest))
            throw new InvalidDataException("As regras ou o bloqueio do perfil estão danificados.");
        return new(p.Rules,p.Lock,null);
    }

    public void Save(string path)
    {
        var output = Path.GetFullPath(path);
        var mutexId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(output.ToUpperInvariant())));
        using var mutex = new Mutex(false,@"Local\PDFStudio.PrintProfile." + mutexId);
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(8))) throw new IOException("O perfil está em uso em outra janela."); }
        catch (AbandonedMutexException) { }
        try
        {
            if (File.Exists(output) && new FileInfo(output).Length > 0)
            {
                var existing = Open(output);
                if (existing.IsLocked)
                {
                    var revision = existing.Revision();
                    if (revision == Revision()) return;
                    if (revision != _authorizedRevision) throw new InvalidOperationException("Abra e desbloqueie o perfil de destino antes de substituí-lo.");
                }
            }
            var stage = Path.Combine(Path.GetDirectoryName(output)!, $".pdfstudio-{Guid.NewGuid():N}.tmp");
            try { File.WriteAllBytes(stage,Encode()); File.Move(stage,output,true); }
            finally { File.Delete(stage); }
        }
        finally { mutex.ReleaseMutex(); }
    }
}
