namespace RedmineGestor.Services;

/// <summary>
/// Lee un archivo con una línea "Nombre-Del-Header: valor" (el formato que acepta curl -H @archivo).
/// El valor nunca se muestra ni se registra: solo se agrega a las solicitudes.
/// </summary>
public static class HeaderFile
{
    public static bool TryRead(string path, out string name, out string value)
    {
        name = value = "";
        try
        {
            var full = AppConfig.Expand(path);
            if (!File.Exists(full)) return false;
            foreach (var raw in File.ReadAllLines(full))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                int i = line.IndexOf(':');
                if (i <= 0) continue;
                name = line[..i].Trim();
                value = line[(i + 1)..].Trim();
                return name.Length > 0 && value.Length > 0;
            }
        }
        catch
        {
            // sin acceso al archivo
        }
        return false;
    }
}
