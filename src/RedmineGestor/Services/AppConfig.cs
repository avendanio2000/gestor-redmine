using System.Text.Json;

namespace RedmineGestor.Services;

/// <summary>
/// Configuración local en %APPDATA%\RedmineGestor\config.json. No guarda claves: esas van cifradas aparte (ver
/// <see cref="Secrets"/>) o en los archivos de header que indique cada usuario.
/// </summary>
public sealed class AppConfig
{
    public string RedmineUrl { get; set; } = "https://redmine.dguiaf-gcba.gov.ar";

    /// <summary>Archivo con una línea "X-Redmine-API-Key: &lt;clave&gt;".</summary>
    public string RedmineHeaderFile { get; set; } = @"%USERPROFILE%\.redmine\header.txt";

    public string GitLabUrl { get; set; } = "https://gitlabprod01.dguiaf-gcba.gov.ar";

    /// <summary>Archivo con una línea "PRIVATE-TOKEN: &lt;token&gt;" (alcance read_api). Lo crea el usuario.</summary>
    public string GitLabHeaderFile { get; set; } = @"%USERPROFILE%\.gitlab\header.txt";

    /// <summary>Carpeta raíz de las carpetas de trabajo locales por ticket.</summary>
    public string WorkRoot { get; set; } = @"C:\Trabajo\Redmine";

    /// <summary>Nombre de la carpeta de cada ticket; {id} se reemplaza por el número.</summary>
    public string WorkFolderPattern { get; set; } = "RM-{id}";

    /// <summary>Días sin cambios para considerar un ticket "dormido".</summary>
    public int DormantDays { get; set; } = 30;

    /// <summary>
    /// Tickets que sigo aunque no estén asignados a mí (lista local: no se escribe nada en Redmine).
    /// Se muestran con sus hijos abiertos.
    /// </summary>
    public List<int> FollowedIssues { get; set; } = new();

    /// <summary>Tickets que marqué como "destacados" en el árbol para tenerlos más a la vista (solo local).</summary>
    public List<int> HighlightedIssues { get; set; } = new();

    /// <summary>En el tablero de estados, ocultar las tarjetas de los estados sin horas imputadas.</summary>
    public bool BoardHideEmpty { get; set; }

    /// <summary>Sumar también los tickets abiertos que monitoreo en Redmine (botón "Monitorizar").</summary>
    public bool IncludeWatched { get; set; } = true;

    /// <summary>Agrupadores cuyo árbol completo se puede explorar (alcance "Agrupadores").</summary>
    public List<int> Groupers { get; set; } = new();

    /// <summary>Último alcance elegido: Mios, Agrupadores o Proyecto.</summary>
    public string LastScope { get; set; } = "Mios";

    /// <summary>Último agrupador (0 = todos) y último proyecto elegidos (-1 = todos los proyectos, 0 = sin elegir).</summary>
    public int LastGrouper { get; set; }
    public int LastProject { get; set; }

    /// <summary>Búsquedas recientes del buscador de la barra (la más nueva primero).</summary>
    public List<string> RecentSearches { get; set; } = new();

    /// <summary>En el alcance Agrupadores, incluir también los tickets cerrados.</summary>
    public bool IncludeClosed { get; set; }

    /// <summary>Tarjeta del título inmovilizada arriba del panel central.</summary>
    public bool HeaderPinned { get; set; }

    /// <summary>Color de fondo de la tarjeta del título ("#RRGGBB"); vacío = el predeterminado.</summary>
    public string HeaderColor { get; set; } = "#377D22";

    /// <summary>Usar ese mismo color también en las tarjetas finales (sin hijos) del árbol.</summary>
    public bool ColorTreeLeaves { get; set; } = true;

    /// <summary>
    /// Posición de los divisores que arrastró el usuario (píxeles; 0 = la predeterminada): ancho del árbol, ancho
    /// del panel derecho, alto de los adjuntos y proporción de la lista en la pestaña Fuentes.
    /// </summary>
    public int LeftPanelWidth { get; set; }
    public int RightPanelWidth { get; set; }
    public int AttachmentsHeight { get; set; }
    public double SourcesListRatio { get; set; }

    /// <summary>
    /// Anchos de columnas ajustados a mano en las ventanas de horas (ventana → columna → píxeles a 96 DPI) y si se
    /// muestra la columna "Cargado el". Valen para cualquier ticket o nodo.
    /// </summary>
    public Dictionary<string, Dictionary<string, int>> GridColumnWidths { get; set; } = new();
    public bool HoursLoadedColumn { get; set; }

    /// <summary>Voz SAPI5 para leer la vista previa; vacío = la primera en español.</summary>
    public string Voice { get; set; } = "";

    /// <summary>Modelo para los resúmenes ("haiku", "sonnet" u "opus") y alto del panel de resumen (0 = predeterminado).</summary>
    public string SummaryModel { get; set; } = "haiku";

    /// <summary>Largo del resumen: "compacto", "medio" o "full".</summary>
    public string SummaryLength { get; set; } = "compacto";

    public int SummaryHeight { get; set; }

    /// <summary>
    /// De dónde salen los resúmenes: "claude" (comando claude con tu plan), "api" (clave de API), "web" (claude.ai a
    /// mano) o "basico" (sin IA). Vacío = automático.
    /// </summary>
    public string SummaryMode { get; set; } = "";

    /// <summary>Ruta del comando claude (claude.exe o cli.js) si no se lo encuentra solo; vacío = buscarlo.</summary>
    public string ClaudeCommand { get; set; } = "";

    /// <summary>Ver los documentos de Word por páginas, con el Word real dentro de la vista previa.</summary>
    public bool WordByPages { get; set; }

    /// <summary>Ver planillas y presentaciones por páginas (se convierten a PDF con Excel o PowerPoint).</summary>
    public bool OfficeByPages { get; set; }

    /// <summary>Tamaño de la ventana de lectura (0 = hoja vertical casi del alto de la pantalla).</summary>
    public int ReaderWidth { get; set; }
    public int ReaderHeight { get; set; }

    /// <summary>Mostrar las miniaturas de las páginas en la ventana de lectura.</summary>
    public bool ReaderThumbnails { get; set; } = true;

    /// <summary>Ancho de las miniaturas y alto del resumen en la ventana de lectura (0 = predeterminado).</summary>
    public int ReaderThumbsWidth { get; set; }
    public int ReaderSummaryHeight { get; set; }

    /// <summary>Apariencia: "Oscuro" o "Claro".</summary>
    public string Appearance { get; set; } = "Claro";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsLightMode => string.Equals(Appearance, "Claro", StringComparison.OrdinalIgnoreCase);

    /// <summary>Ambientes que se muestran en el panel de trabajo, en orden.</summary>
    public List<string> Environments { get; set; } = new() { "DEV", "TEST", "PROD" };

    /// <summary>
    /// Equivalencias de los campos de lista que la API devuelve como número (el catálogo /custom_fields.json
    /// exige ser administrador). Campo → (valor → texto). Las completa cada uno en config.json.
    /// </summary>
    public Dictionary<string, Dictionary<string, string>> ListValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // al leerlas de config.json se vuelve a comparar sin distinguir mayúsculas
    private void CompleteListValues()
    {
        ListValues = new Dictionary<string, Dictionary<string, string>>(ListValues ?? new(), StringComparer.OrdinalIgnoreCase);
        GridColumnWidths ??= new();
        HighlightedIssues ??= new();
    }
    // ───────────────────────────────────────────────────────────────────────

    public static string ConfigDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RedmineGestor");
    public static string ConfigPath => Path.Combine(ConfigDir, "config.json");
    public static string CacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RedmineGestor", "cache");
    public static string OpenedAttachmentDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RedmineGestor", "abiertos");
    public static string AttachmentCacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RedmineGestor", "adjuntos");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), Json);
                if (cfg != null)
                {
                    cfg.CompleteListValues();
                    return cfg;
                }
            }
        }
        catch
        {
            // config dañada: se usan los valores por defecto (no se pisa el archivo)
            return new AppConfig();
        }
        var def = new AppConfig();
        def.Save();
        return def;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, Json));
        }
        catch
        {
            // no es crítico
        }
    }

    public static string Expand(string path) => Environment.ExpandEnvironmentVariables(path ?? "");

    public string WorkFolderFor(int issueId)
        => Path.Combine(Expand(WorkRoot), WorkFolderPattern.Replace("{id}", issueId.ToString()));

    public string ListLabel(string field, string raw)
        => ListValues.TryGetValue(field.Trim(), out var map) && map.TryGetValue(raw, out var label) ? label : raw;

    public bool HasListMapping(string field, string raw)
        => ListValues.TryGetValue(field.Trim(), out var map) && map.ContainsKey(raw);
}
