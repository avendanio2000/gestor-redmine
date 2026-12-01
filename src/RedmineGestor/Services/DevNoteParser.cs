using System.Text.RegularExpressions;
using RedmineGestor.Models;

namespace RedmineGestor.Services;

/// <summary>Datos del bloque "Desarrollo" que dejo en las notas del ticket.</summary>
public sealed class DevInfo
{
    public string? Origin { get; set; }
    public string? Branch { get; set; }
    public string? Repository { get; set; }
    public string? MergeRequestUrl { get; set; }
    public List<string> Applications { get; } = new();

    /// <summary>De dónde salió: "nota del 18/11/2026 16:58 (autor…)", "descripción", "campo Link a Repositorio".</summary>
    public string Source { get; set; } = "";

    public bool IsEmpty => Branch == null && Repository == null && MergeRequestUrl == null && Applications.Count == 0;

    /// <summary>Ruta del proyecto en GitLab (grupo/subgrupo/proyecto) a partir del repositorio o del MR.</summary>
    public string? ProjectPath
    {
        get
        {
            var url = Repository ?? MergeRequestUrl;
            if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            var path = uri.AbsolutePath.Trim('/');
            int cut = path.IndexOf("/-/", StringComparison.Ordinal);
            if (cut >= 0) path = path[..cut];
            if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
            return path.Length > 0 ? path : null;
        }
    }

    public int? MergeRequestIid
    {
        get
        {
            if (MergeRequestUrl == null) return null;
            var m = Regex.Match(MergeRequestUrl, @"merge_requests/(\d+)");
            return m.Success ? int.Parse(m.Groups[1].Value) : null;
        }
    }
}

public static partial class DevNoteParser
{
    [GeneratedRegex(@"^(?<k>Origin|Origen|Branch|Rama|Repositorio|Repo|Merge\s*Request|MR)\s*:\s*(?<v>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex KeyValue();

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex Url();

    /// <summary>Busca el bloque más reciente con datos de desarrollo (notas → descripción → campo Link a Repositorio).</summary>
    public static DevInfo Parse(Issue issue)
    {
        var result = new DevInfo();
        var journals = (issue.Journals ?? new()).Where(j => !string.IsNullOrWhiteSpace(j.Notes)).OrderByDescending(j => j.CreatedOn);
        foreach (var j in journals)
        {
            var info = ParseText(j.Notes!);
            if (!info.IsEmpty)
            {
                info.Source = $"nota del {j.CreatedOn.ToLocalTime():dd/MM/yyyy HH:mm} ({j.User?.Name})";
                result = info;
                break;
            }
        }
        if (result.IsEmpty && !string.IsNullOrWhiteSpace(issue.Description))
        {
            var info = ParseText(issue.Description!);
            if (!info.IsEmpty) { info.Source = "descripción"; result = info; }
        }
        var link = issue.CustomFieldRaw("Link a Repositorio");
        if (result.Repository == null && !string.IsNullOrWhiteSpace(link))
        {
            result.Repository = link;
            if (string.IsNullOrEmpty(result.Source)) result.Source = "campo Link a Repositorio";
        }
        return result;
    }

    public static DevInfo ParseText(string text)
    {
        var info = new DevInfo();
        var lines = text.Replace("\r", "").Split('\n');
        bool inApps = false;
        foreach (var raw in lines)
        {
            // limpiar markdown/textile: **, __, #, h3., viñetas
            var line = Regex.Replace(raw, @"(\*\*|__|`)", "").Trim();
            line = Regex.Replace(line, @"^(#+|h\d\.)\s*", "").Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith("Aplicaciones Afectadas", StringComparison.OrdinalIgnoreCase)) { inApps = true; continue; }
            if (inApps)
            {
                if (raw.TrimStart().StartsWith('#') || KeyValue().IsMatch(line) || line.Equals("Desarrollo", StringComparison.OrdinalIgnoreCase)) inApps = false;
                else { info.Applications.Add(line.TrimStart('-', '•').Trim()); continue; }
            }

            var m = KeyValue().Match(line);
            if (!m.Success) continue;
            var key = m.Groups["k"].Value.ToLowerInvariant().Replace(" ", "");
            var value = m.Groups["v"].Value.Trim().TrimStart(':').Trim();
            var url = Url().Match(value);
            switch (key)
            {
                case "origin": case "origen": info.Origin = value; break;
                case "branch": case "rama": info.Branch = value; break;
                case "repositorio": case "repo": info.Repository = url.Success ? url.Value : value; break;
                case "mergerequest": case "mr": info.MergeRequestUrl = url.Success ? url.Value : value; break;
            }
        }
        return info;
    }
}
