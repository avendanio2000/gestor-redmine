using RedmineGestor.Models;

namespace RedmineGestor.Services;

public enum EnvState { Unknown, Pending, Published }

public sealed class EnvStatus
{
    public string Name { get; init; } = "";
    public EnvState State { get; set; } = EnvState.Unknown;
    public string Detail { get; set; } = "sin datos";
    public string Source { get; set; } = "";
}

/// <summary>
/// Estado de publicación por ambiente. El origen definitivo está POR DEFINIR: mientras tanto se infiere de
/// Redmine (estado del ticket y campos de pasaje) y, si hay token, de los environments de GitLab.
/// </summary>
public static class EnvironmentStatusService
{
    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DEV"] = new[] { "dev", "desa", "desarrollo", "development" },
        ["TEST"] = new[] { "test", "testing", "qa", "homo", "homologacion", "staging" },
        ["PROD"] = new[] { "prod", "produccion", "producción", "production" },
    };

    public static List<EnvStatus> Build(AppConfig cfg, Issue issue, DevInfo dev, GlMergeRequest? mr, List<GlEnvironment>? envs)
    {
        var list = cfg.Environments.Select(e => new EnvStatus { Name = e }).ToList();
        var status = issue.StatusName.ToLowerInvariant();

        EnvStatus? Get(string name) => list.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        // 1) Redmine: estado del ticket
        if (status.Contains("test") || status.Contains("qa"))
            Set(Get("TEST"), EnvState.Published, $"ticket en \"{issue.StatusName}\"", "Redmine");
        if (status.Contains("solicitud de pasaje") || status.Contains("armado de pasaje") || status.Contains("go - no go") || status.Contains("go / no go"))
            Set(Get("PROD"), EnvState.Pending, $"ticket en \"{issue.StatusName}\"", "Redmine");
        if (status.Contains("pasaje a producc") || status.Contains("pasaje prod") || status.Contains("finalizad") || status.Contains("completo") || status.EndsWith("produccion"))
            Set(Get("PROD"), EnvState.Published, $"ticket en \"{issue.StatusName}\"", "Redmine");

        // 2) Redmine: campos "Nro. Pasaje X" y "Tipo de pasaje X", si el proyecto los tiene (uno por cada X)
        const string number = "Nro. Pasaje ";
        foreach (var srv in issue.CustomFields.Select(f => f.Name.Trim()).Where(n => n.StartsWith(number, StringComparison.OrdinalIgnoreCase))
                     .Select(n => n[number.Length..]).ToList())
        {
            var nro = issue.CustomFieldRaw($"Nro. Pasaje {srv}");
            if (string.IsNullOrWhiteSpace(nro)) continue;
            var tipo = issue.CustomFieldRaw($"Tipo de pasaje {srv}");
            var prod = Get("PROD");
            if (prod != null && prod.State != EnvState.Published)
                Set(prod, EnvState.Pending, $"pasaje {srv} N° {nro}" + (tipo != null ? $" (tipo {cfg.ListLabel($"Tipo de pasaje {srv}", tipo)})" : ""), "Redmine");
        }

        // 3) GitLab: environments y último deployment
        if (envs != null)
        {
            foreach (var e in list)
            {
                var aliases = Aliases.TryGetValue(e.Name, out var a) ? a : new[] { e.Name.ToLowerInvariant() };
                var gl = envs.FirstOrDefault(x => aliases.Any(al => x.Name.ToLowerInvariant().Contains(al)));
                var dep = gl?.LastDeployment;
                if (dep == null) continue;
                bool mine = (dev.Branch != null && string.Equals(dep.Ref, dev.Branch, StringComparison.OrdinalIgnoreCase))
                            || (mr?.MergedAt != null && dep.CreatedAt >= mr.MergedAt && string.Equals(dep.Ref, mr.TargetBranch, StringComparison.OrdinalIgnoreCase));
                var when = dep.CreatedAt?.ToLocalTime().ToString("dd/MM HH:mm") ?? "";
                if (mine) Set(e, EnvState.Published, $"deploy {dep.Ref} {when}", "GitLab");
                else if (e.State == EnvState.Unknown) e.Detail = $"último deploy: {dep.Ref} {when}";
            }
        }
        return list;
    }

    private static void Set(EnvStatus? e, EnvState state, string detail, string source)
    {
        if (e == null || e.State > state) return;
        e.State = state;
        e.Detail = detail;
        e.Source = source;
    }
}
