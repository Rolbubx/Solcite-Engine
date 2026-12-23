using System.Security.Cryptography;

namespace SolciteEngine.Editor;

/// <summary>
/// The secret an MCP client must send (<c>Authorization: Bearer token</c>). It is made once and kept in the user's local
/// application data, readable by that user only, so a client configured with it keeps working after a restart.
/// Delete the file to get a new one.
/// </summary>
public static class McpToken
{
    private const int Length = 64;   // 32 random bytes in hex

    public static string DefaultPath
    {
        get
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            return Path.Combine(root, "SolciteEngine", "mcp-token");
        }
    }

    /// <summary>The token kept in <paramref name="path"/>; a new one is written there if it holds none.</summary>
    public static string LoadOrCreate(string path)
    {
        if (File.Exists(path))
        {
            string saved = File.ReadAllText(path).Trim();
            if (saved.Length == Length && saved.All(char.IsAsciiHexDigit)) return saved;
            File.Delete(path);   // made again below, with the right permissions
        }

        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(Length / 2)).ToLowerInvariant();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var writer = new StreamWriter(path, options)) writer.Write(token);
        return token;
    }
}
