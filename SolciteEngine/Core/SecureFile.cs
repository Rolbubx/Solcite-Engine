using System.Security.Cryptography;

namespace SolciteEngine.Core;

/// <summary>A file that is encrypted with a key this program does not have, or that was changed.</summary>
public sealed class SecureFileException : IOException
{
    public SecureFileException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Scene files encrypted with AES-256-GCM: a project's <c>S_Scene/</c> (with the project's key) and the levels of a saved
/// game (with the key of its build). Layout: magic, the key's id, nonce, tag, encrypted bytes.
/// <para>The nonce comes from the content, so the same content always gives the same bytes: a file that did not change
/// is not seen as changed by git, and the asset pack of the last Save can be reused.</para>
/// <para>A file that is not encrypted is read as it is (projects and games from before).</para>
/// </summary>
public static class SecureFile
{
    public const int KeySize = 32;

    // The zero byte makes git see a binary file, whatever follows: it must never convert line endings in it
    private static readonly byte[] Magic = { (byte)'S', (byte)'O', (byte)'L', (byte)'E', (byte)'N', (byte)'C', 0, 1 };
    private const int IdSize = 8, NonceSize = 12, TagSize = 16;
    private static readonly int HeaderSize = Magic.Length + IdSize + NonceSize + TagSize;

    private static readonly Dictionary<string, byte[]> Keys = new();

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(KeySize);

    /// <summary>Says which key a file was encrypted with, without giving the key away.</summary>
    public static string KeyId(byte[] key) => Convert.ToHexString(Derive(key, "id"), 0, IdSize).ToLowerInvariant();

    /// <summary>Lets files encrypted with <paramref name="key"/> be read.</summary>
    public static void AddKey(byte[] key)
    {
        if (key.Length != KeySize) throw new ArgumentException($"A key has {KeySize} bytes.", nameof(key));
        lock (Keys) Keys[KeyId(key)] = (byte[])key.Clone();
    }

    public static bool IsEncrypted(ReadOnlySpan<byte> data) => data.Length >= HeaderSize && data[..Magic.Length].SequenceEqual(Magic);

    public static byte[] Encrypt(ReadOnlySpan<byte> plain, byte[] key)
    {
        var file = new byte[HeaderSize + plain.Length];
        Magic.CopyTo(file, 0);
        Derive(key, "id").AsSpan(0, IdSize).CopyTo(file.AsSpan(Magic.Length));
        var nonce = file.AsSpan(Magic.Length + IdSize, NonceSize);
        using (var hmac = new HMACSHA256(Derive(key, "nonce"))) hmac.ComputeHash(plain.ToArray()).AsSpan(0, NonceSize).CopyTo(nonce);
        using var aes = new AesGcm(Derive(key, "data"), TagSize);
        aes.Encrypt(nonce, plain, file.AsSpan(HeaderSize), file.AsSpan(Magic.Length + IdSize + NonceSize, TagSize));
        return file;
    }

    /// <summary>The content of <paramref name="file"/>; bytes that are not encrypted come back as they are.</summary>
    public static byte[] Decrypt(byte[] file, string name)
    {
        if (!IsEncrypted(file)) return file;
        string id = Convert.ToHexString(file, Magic.Length, IdSize).ToLowerInvariant();
        byte[]? key;
        lock (Keys) Keys.TryGetValue(id, out key);
        if (key == null) throw new SecureFileException($"'{name}' is encrypted and its key is not on this computer.");

        var plain = new byte[file.Length - HeaderSize];
        try
        {
            using var aes = new AesGcm(Derive(key, "data"), TagSize);
            aes.Decrypt(file.AsSpan(Magic.Length + IdSize, NonceSize), file.AsSpan(HeaderSize),
                file.AsSpan(Magic.Length + IdSize + NonceSize, TagSize), plain);
        }
        catch (CryptographicException e)
        {
            throw new SecureFileException($"'{name}' is damaged or was changed outside the editor.", e);
        }
        return plain;
    }

    public static byte[] ReadAllBytes(string path) => Decrypt(File.ReadAllBytes(path), path);

    /// <summary>Like <see cref="File.OpenRead"/>, decrypting in memory when the file is encrypted.</summary>
    public static Stream OpenRead(string path)
    {
        var stream = File.OpenRead(path);
        var head = new byte[HeaderSize];
        int read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        if (read < HeaderSize || !IsEncrypted(head)) return stream;
        using (stream)
        {
            var all = new byte[stream.Length];
            stream.ReadExactly(all);
            return new MemoryStream(Decrypt(all, path), writable: false);
        }
    }

    private static byte[] Derive(byte[] key, string use) => HMACSHA256.HashData(key, System.Text.Encoding.UTF8.GetBytes("solcite-" + use));
}
