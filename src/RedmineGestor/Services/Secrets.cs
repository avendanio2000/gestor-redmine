using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RedmineGestor.Services;

/// <summary>
/// Las claves que se cargan desde la pantalla de conexiones, cifradas por Windows para el usuario que inició sesión
/// (DPAPI): quedan en %APPDATA%\RedmineGestor\claves.dat, fuera del proyecto, y no sirven en otra cuenta ni en otra
/// PC. Quien prefiera sus archivos de header puede seguir usándolos: se miran si no hay clave guardada. Los valores
/// nunca se muestran ni se registran.
/// </summary>
public static class Secrets
{
    public const string Redmine = "redmine", GitLab = "gitlab", Claude = "claude";

    private static string FilePath => Path.Combine(AppConfig.ConfigDir, "claves.dat");

    /// <summary>La clave guardada, o "" si no hay.</summary>
    public static string Get(string name) => Load().GetValueOrDefault(name, "");

    /// <summary>true si hay una clave guardada con ese nombre.</summary>
    public static bool Has(string name) => Get(name).Length > 0;

    /// <summary>Guarda la clave (vacía = quitarla).</summary>
    public static void Set(string name, string value)
    {
        var all = Load();
        value = value.Trim();
        if (value.Length == 0) all.Remove(name);
        else all[name] = value;
        if (all.Count == 0)
        {
            if (File.Exists(FilePath)) File.Delete(FilePath); // sin claves no queda archivo
            return;
        }
        Directory.CreateDirectory(AppConfig.ConfigDir);
        var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(all));
        File.WriteAllBytes(FilePath, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
    }

    private static Dictionary<string, string> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? new();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
        {
            return new(); // archivo dañado o de otra cuenta: se vuelven a cargar desde la pantalla
        }
    }

    // ── de dónde sale cada clave ───────────────────────────────────────────

    /// <summary>El header para Redmine: la clave guardada o, si no hay, la del archivo configurado.</summary>
    public static bool TryRedmine(AppConfig config, out string name, out string value)
        => TryHeader(Redmine, "X-Redmine-API-Key", config.RedmineHeaderFile, out name, out value);

    public static bool TryGitLab(AppConfig config, out string name, out string value)
        => TryHeader(GitLab, "PRIVATE-TOKEN", config.GitLabHeaderFile, out name, out value);

    private static bool TryHeader(string secret, string header, string file, out string name, out string value)
    {
        value = Get(secret);
        if (value.Length > 0)
        {
            name = header;
            return true;
        }
        return HeaderFile.TryRead(file, out name, out value);
    }
}
