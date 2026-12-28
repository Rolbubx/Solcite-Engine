using System.Text.Json;
using System.Text.Json.Nodes;
using SolciteEngine.Core;

namespace SolciteEngine.Editor;

/// <summary>
/// The key that encrypts a project's scenes. It is kept on this computer, in the user's data folder, never in the project:
/// <c>infos.json</c> only says which key it is (<c>KeyId</c>). To open the project on another computer, or to let someone
/// else work on it, the key is copied as text and pasted there.
/// </summary>
public static class ProjectKeys
{
    public const string Prefix = "SOLCITE-KEY-";
    private const string IdField = "KeyId";

    private static string? _folder;

    /// <summary>Where the keys are (tests use a folder of their own).</summary>
    public static string Folder
    {
        get => _folder ??= Path.Combine(ShaderCache.UserDataFolder, "keys");
        set => _folder = value;
    }

    private static string FileOf(string id) => Path.Combine(Folder, id + ".key");

    /// <summary>Which key the project was encrypted with, from infos.json. Null if it does not say.</summary>
    public static string? IdOf(ProjectPaths project)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(Path.Combine(project.Root, ProjectPaths.ProjectFileName)))?[IdField]?.ToString() is
                { Length: > 0 } id && id.All(char.IsAsciiHexDigit) ? id : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Makes the key of a new (or converted) project and notes its id in infos.json.</summary>
    public static byte[] Create(ProjectPaths project)
    {
        var key = SecureFile.NewKey();
        Store(key);
        string file = Path.Combine(project.Root, ProjectPaths.ProjectFileName);
        var info = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject();
        info[IdField] = SecureFile.KeyId(key);
        File.WriteAllText(file, info.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return key;
    }

    /// <summary>The project's key if this computer has it (it can then read the project's files), or null.</summary>
    public static byte[]? Load(ProjectPaths project)
    {
        if (IdOf(project) is not { } id) return null;
        try
        {
            if (!File.Exists(FileOf(id)) || Parse(File.ReadAllText(FileOf(id))) is not { } key || SecureFile.KeyId(key) != id) return null;
            SecureFile.AddKey(key);
            return key;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The key as text, to be copied to another computer.</summary>
    public static string ToText(byte[] key) => Prefix + Convert.ToBase64String(key).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static byte[]? Parse(string text)
    {
        text = text.Trim();
        if (!text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        string base64 = text[Prefix.Length..].Replace('-', '+').Replace('_', '/');
        var key = new byte[SecureFile.KeySize + 3];
        return Convert.TryFromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '='), key, out int length) && length == SecureFile.KeySize
            ? key[..length] : null;
    }

    /// <summary>Keeps a key pasted by the user, if it is the project's one. Returns what is wrong with it, or null.</summary>
    public static string? Import(ProjectPaths project, string text)
    {
        if (Parse(text) is not { } key) return $"That is not a project key (it starts with {Prefix}).";
        if (IdOf(project) != SecureFile.KeyId(key)) return "That is the key of another project.";
        try
        {
            Store(key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"The key could not be kept: {e.Message}";
        }
        SecureFile.AddKey(key);
        return null;
    }

    private static void Store(byte[] key)
    {
        Directory.CreateDirectory(Folder);
        string file = FileOf(SecureFile.KeyId(key));
        File.WriteAllText(file, ToText(key));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        SecureFile.AddKey(key);
    }
}
