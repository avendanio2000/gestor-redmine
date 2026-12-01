using System.Net;
using System.Text.Json;

namespace RedmineGestor.Services;

/// <summary>
/// "Probar conexión": una sola lectura (GET) a Redmine o GitLab con la dirección y la clave que se estén cargando.
/// Devuelven quién quedó conectado o explican qué falla. La clave viaja solo por https y no se registra.
/// </summary>
public static class ConnectionTests
{
    /// <summary>La dirección sin barra final y siempre por https.</summary>
    public static string Normalize(string url)
    {
        url = url.Trim().TrimEnd('/');
        if (url.Length == 0) return "";
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) url = url[7..];
        return url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url : "https://" + url;
    }

    public static async Task<string> RedmineAsync(string url, string header, string key, CancellationToken ct)
    {
        using var json = await GetAsync("Redmine", url, "/users/current.json", header, key, ct);
        var user = json.RootElement.GetProperty("user");
        return $"Conectado como {Text(user, "firstname")} {Text(user, "lastname")}.";
    }

    public static async Task<string> GitLabAsync(string url, string header, string token, CancellationToken ct)
    {
        using var json = await GetAsync("GitLab", url, "/api/v4/user", header, token, ct);
        return $"Conectado como {Text(json.RootElement, "name")}.";
    }

    private static string Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";

    private static async Task<JsonDocument> GetAsync(string service, string url, string path, string header, string key, CancellationToken ct)
    {
        if (!Uri.TryCreate(Normalize(url) + path, UriKind.Absolute, out var address))
            throw new InvalidOperationException($"La dirección de {service} no es válida.");

        // sin redirecciones: un login por http no debe recibir la clave
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.ParseAdd("RedmineGestor/0.1");
        request.Headers.TryAddWithoutValidation(header, key);
        try
        {
            using var response = await http.SendAsync(request, ct);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400 or 401) throw new InvalidOperationException($"{service} no aceptó la clave.");
            if (status == 403)
                throw new InvalidOperationException(service == "GitLab" ? "El token no alcanza: necesita el permiso read_api." : "Redmine negó el acceso: revisá que la API REST esté habilitada.");
            if (status == 404) throw new InvalidOperationException($"En esa dirección no responde la API de {service}.");
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{service} respondió {status} {response.ReasonPhrase}.");
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException ex) { throw new InvalidOperationException($"No se pudo llegar a {address.Host}: {ex.Message}"); }
        catch (JsonException) { throw new InvalidOperationException($"Esa dirección no respondió como la API de {service}."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new InvalidOperationException($"{address.Host} no respondió a tiempo."); }
    }
}
