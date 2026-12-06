using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AutoTrad.Core.Pipeline;

/// <summary>
/// Clés d'API de l'utilisateur, enregistrées dans %APPDATA%\AutoTrad\secrets.dat.
/// Sous Windows, le fichier est chiffré avec DPAPI : seul ton compte Windows peut le relire.
/// Ailleurs, il est protégé par les droits du fichier (lecture réservée à l'utilisateur).
/// Si une clé n'est pas enregistrée, on se rabat sur la variable d'environnement correspondante.
/// </summary>
public static class SecretStore
{
    public const string AnthropicKey = "ANTHROPIC_API_KEY";
    public const string DeepLKey = "DEEPL_API_KEY";

    private static readonly byte[] Entropy = "AutoTrad.SecretStore.v1"u8.ToArray();

    public static string FilePath => Path.Combine(AppSettings.UserDirectory, "secrets.dat");

    /// <summary>Clé enregistrée, sinon variable d'environnement, sinon null.</summary>
    public static string? Get(string name)
    {
        var all = ReadAll();
        if (all.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)) return value;
        var env = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(env) ? null : env;
    }

    /// <summary>Valeur enregistrée uniquement (sans la variable d'environnement).</summary>
    public static string GetStored(string name) => ReadAll().GetValueOrDefault(name) ?? "";

    public static bool IsFromEnvironment(string name) =>
        string.IsNullOrWhiteSpace(GetStored(name)) && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name));

    /// <summary>Enregistre (ou efface, si vide) une clé.</summary>
    public static void Set(string name, string? value)
    {
        var all = ReadAll();
        if (string.IsNullOrWhiteSpace(value)) all.Remove(name);
        else all[name] = value.Trim();
        WriteAll(all);
    }

    private static Dictionary<string, string> ReadAll()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            var json = Unprotect(File.ReadAllBytes(FilePath));
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
        {
            return new(); // fichier d'un autre compte ou abîmé : on repart de zéro
        }
    }

    private static void WriteAll(Dictionary<string, string> all)
    {
        Directory.CreateDirectory(AppSettings.UserDirectory);
        var bytes = Protect(JsonSerializer.SerializeToUtf8Bytes(all));
        File.WriteAllBytes(FilePath, bytes);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static byte[] Protect(byte[] data) =>
        OperatingSystem.IsWindows() ? ProtectWindows(data) : data;

    private static string Unprotect(byte[] data) =>
        Encoding.UTF8.GetString(OperatingSystem.IsWindows() ? UnprotectWindows(data) : data);

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWindows(byte[] data) =>
        ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWindows(byte[] data) =>
        ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
}
