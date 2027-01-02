using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Connections;

/// <summary>
/// Sign-ins for connections, in Kugg's own folder and never in a workspace, so that sharing or exporting a workspace
/// cannot bring one along. Each is encrypted and tied to its connection and site: another connection, or the same one
/// pointed at another site, cannot use it. The key lies in the same folder. That stops a secret from being read by
/// accident. It does not stop a person who can read the whole folder.
/// </summary>
internal sealed class CredentialStore(string? root = null)
{
    private sealed record Sealed(string Method, string? Account, byte[] Nonce, byte[] Tag, byte[] Secret);

    private readonly string _root = root ?? Path.Combine(KuggHome.Directory, "credentials");

    internal bool Any(string workspace) => Directory.Exists(Folder(workspace)) && Directory.EnumerateFiles(Folder(workspace), "*.json").Any();

    /// <summary>Changes with every sign-in, so that a new one is tried at once.</summary>
    internal string? Stamp(string workspace, ConnectionDefinition connection) =>
        File.Exists(PathOf(workspace, connection.Id)) ? File.GetLastWriteTimeUtc(PathOf(workspace, connection.Id)).Ticks.ToString() : null;

    internal void Save(string workspace, ConnectionDefinition connection, SignIn signIn)
    {
        PrivateFolder(_root);
        PrivateFolder(Folder(workspace));
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var plain = Encoding.UTF8.GetBytes(signIn.Secret);
        var cipher = new byte[plain.Length];
        using (var aes = new AesGcm(Key(create: true)!, tag.Length))
            aes.Encrypt(nonce, plain, cipher, tag, Context(workspace, connection, signIn.Method, signIn.ClientId));
        WritePrivate(PathOf(workspace, connection.Id),
            JsonSerializer.SerializeToUtf8Bytes(new Sealed(signIn.Method, signIn.ClientId, nonce, tag, cipher)), overwrite: true);
    }

    /// <summary>Null when there is none, or when it was made for another site or cannot be read. The owner then signs in again.</summary>
    internal SignIn? Read(string workspace, ConnectionDefinition connection)
    {
        var path = PathOf(workspace, connection.Id);
        try
        {
            if (!File.Exists(path) || Key(create: false) is not { } key ||
                JsonSerializer.Deserialize<Sealed>(File.ReadAllBytes(path)) is not { Nonce: not null, Tag: not null, Secret: not null } saved) return null;
            var plain = new byte[saved.Secret.Length];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(saved.Nonce, saved.Secret, saved.Tag, plain, Context(workspace, connection, saved.Method, saved.Account));
            return new(saved.Method, saved.Account, Encoding.UTF8.GetString(plain));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or CryptographicException or ArgumentException) { return null; }
    }

    internal void Delete(string workspace, string connection)
    {
        if (ExistingFolder(workspace)) File.Delete(PathOf(workspace, connection));
    }

    internal void DeleteAll(string workspace)
    {
        if (ExistingFolder(workspace)) Directory.Delete(Folder(workspace), true);
    }

    private bool ExistingFolder(string workspace) => Directory.Exists(Folder(workspace));

    private string Folder(string workspace) => Regex.IsMatch(workspace, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,127}\z")
        ? Path.Combine(_root, workspace) : throw new InvalidDataException("Invalid workspace.");

    private string PathOf(string workspace, string connection) => Regex.IsMatch(connection, @"\A[a-z][a-z0-9_-]{0,62}\z")
        ? Path.Combine(Folder(workspace), connection + ".json") : throw new InvalidDataException("Invalid connection.");

    private static byte[] Context(string workspace, ConnectionDefinition connection, string method, string? account) =>
        JsonSerializer.SerializeToUtf8Bytes(new[] { "kugg-sign-in-v1", workspace, connection.Id, connection.Spec.Provider,
            connection.Spec.Organization, connection.Spec.CloudId, method, account });

    private byte[]? Key(bool create)
    {
        var path = Path.Combine(_root, "key");
        if (!File.Exists(path))
        {
            if (!create) return null;
            // Two servers may start together. The first key wins and both use it.
            try { WritePrivate(path, RandomNumberGenerator.GetBytes(32), overwrite: false); }
            catch (IOException) when (File.Exists(path)) { }
        }
        var key = File.ReadAllBytes(path);
        return key.Length == 32 ? key : throw new CryptographicException("Invalid key.");
    }

    private static void PrivateFolder(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void WritePrivate(string path, byte[] content, bool overwrite)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(temp, options)) stream.Write(content);
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }
}
