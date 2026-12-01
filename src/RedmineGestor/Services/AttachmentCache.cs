using RedmineGestor.Models;

namespace RedmineGestor.Services;

/// <summary>
/// Copia local de los adjuntos ya descargados. La comparten la grilla (abrir, guardar) y la vista previa, y evita
/// bajar dos veces a la vez el mismo archivo. Se usa solo desde el hilo de la interfaz.
/// </summary>
public sealed class AttachmentCache(RedmineClient client)
{
    private readonly Dictionary<string, Task<string>> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    public static string PathFor(int issueId, Attachment a)
        => Path.Combine(AppConfig.AttachmentCacheDir, issueId.ToString(), $"{a.Id}_{SafeName(a.Filename)}");

    /// <summary>
    /// Copia aparte, de solo lectura, para abrir con otro programa: así Word o el lector de PDF nunca toman ni
    /// modifican el archivo que usa la vista previa. Si ya estaba (quizá todavía abierta) se vuelve a usar.
    /// </summary>
    public static string CopyForOpening(string cached, string? root = null)
    {
        var folder = Path.Combine(root ?? AppConfig.OpenedAttachmentDir, Path.GetFileName(Path.GetDirectoryName(cached))!);
        var copy = new FileInfo(Path.Combine(folder, Path.GetFileName(cached)));
        if (copy.Exists && copy.Length == new FileInfo(cached).Length) return copy.FullName;
        Directory.CreateDirectory(folder);
        if (copy.Exists) copy.IsReadOnly = false;
        try { File.Copy(cached, copy.FullName, overwrite: true); }
        catch (IOException) when (File.Exists(copy.FullName)) { return copy.FullName; } // la tiene tomada otro programa
        File.SetAttributes(copy.FullName, File.GetAttributes(copy.FullName) | FileAttributes.ReadOnly);
        return copy.FullName;
    }

    public static string SafeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    public bool IsCached(int issueId, Attachment a)
    {
        var path = PathFor(issueId, a);
        return File.Exists(path) && new FileInfo(path).Length == a.Filesize;
    }

    /// <summary>Devuelve la ruta local del adjunto, descargándolo si hace falta.</summary>
    public Task<string> GetAsync(int issueId, Attachment a)
    {
        var path = PathFor(issueId, a);
        if (IsCached(issueId, a)) return Task.FromResult(path);
        if (_inFlight.TryGetValue(path, out var running)) return running;
        var task = DownloadAsync(a, path);
        if (!task.IsCompleted) _inFlight[path] = task;
        return task;
    }

    private async Task<string> DownloadAsync(Attachment a, string path)
    {
        try
        {
            await client.DownloadAttachmentAsync(a, path);
            return path;
        }
        finally
        {
            _inFlight.Remove(path);
        }
    }
}
