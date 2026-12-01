using System.Text.Json;

namespace RedmineGestor.Services;

/// <summary>
/// Cómo quedó la pantalla al cerrar, para volver a abrirla igual. Va en %APPDATA%\RedmineGestor\estado.json, aparte
/// de config.json: así guardarlo al salir no pisa lo que se haya editado a mano en la configuración.
/// </summary>
public sealed class ViewState
{
    public string GroupMode { get; set; } = "";

    /// <summary>Texto del buscador (en el alcance "Todos", la búsqueda ejecutada).</summary>
    public string Search { get; set; } = "";

    /// <summary>Ticket y adjunto que se estaban mirando (0 = ninguno).</summary>
    public int Issue { get; set; }
    public int Attachment { get; set; }

    public bool Board { get; set; }
    public int RightTab { get; set; }
    public bool SummaryOpen { get; set; }

    /// <summary>Grupos y nodos plegados del árbol, y hasta dónde estaba desplazado.</summary>
    public List<string> Collapsed { get; set; } = new();
    public int TreeScroll { get; set; }

    /// <summary>Filtros y orden del tablero (nombre → valor).</summary>
    public Dictionary<string, string> BoardFilters { get; set; } = new();

    private static string FilePath => Path.Combine(AppConfig.ConfigDir, "estado.json");

    public static ViewState Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<ViewState>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // dañado o ilegible: se abre con la pantalla predeterminada
        }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppConfig.ConfigDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // no es crítico
        }
    }
}
