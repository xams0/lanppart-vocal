using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace LanppartVocal;

public sealed record UpdateInfo(
    string Version, string Name, string Notes, string PageUrl,
    string? InstallerUrl, string? InstallerName, long InstallerSize, string? Sha256);

/// <summary>
/// Détecteur de mises à jour : interroge la dernière release GitHub (une requête HTTPS, rien d'autre n'est envoyé).
/// Sans internet (cas normal en LAN) la vérification échoue en silence.
/// </summary>
internal static class Updater
{
    public const string Repo = "xams0/lanppart-vocal";
    public const string ReleasesUrl = $"https://github.com/{Repo}/releases";

    public static Version Current { get; } = Norm(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0));
    public static string CurrentText => Format(Current);

    private static readonly HttpClient Api = NewClient(TimeSpan.FromSeconds(8));
    private static readonly HttpClient Download = NewClient(Timeout.InfiniteTimeSpan);

    private static HttpClient NewClient(TimeSpan timeout)
    {
        var h = new HttpClient { Timeout = timeout };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LanppartVocal", CurrentText));
        return h;
    }

    /// <summary>Renvoie la mise à jour disponible, null si on est à jour. Lève une exception si GitHub est injoignable.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var resp = await Api.SendAsync(req, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // aucune release publiée
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var r = doc.RootElement;

        string tag = Str(r, "tag_name") ?? "";
        if (!TryParseVersion(tag, out var latest) || latest <= Current) return null;

        string? url = null, name = null, sha = null;
        long size = 0;
        if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var n = Str(a, "name") ?? "";
                if (!n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !n.Contains("Setup", StringComparison.OrdinalIgnoreCase)) continue;
                url = Str(a, "browser_download_url");
                name = n;
                size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var l) ? l : 0;
                var digest = Str(a, "digest");
                if (digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = digest[7..];
                break;
            }
        }
        // Le téléchargement ne doit venir que de GitHub.
        if (url != null && !url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase)) url = null;

        string page = Str(r, "html_url") ?? ReleasesUrl;
        if (!page.StartsWith($"https://github.com/{Repo}/", StringComparison.OrdinalIgnoreCase)) page = ReleasesUrl;

        string notes = Str(r, "body") ?? "";
        if (notes.Length > 2000) notes = notes[..2000] + "…";
        return new UpdateInfo(Format(latest), Str(r, "name") ?? tag, notes, page, url, name, size, sha);
    }

    /// <summary>Télécharge l'installateur dans %TEMP% et vérifie sa taille et son empreinte SHA-256.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo u, IProgress<int> progress, CancellationToken ct = default)
    {
        if (u.InstallerUrl == null || u.InstallerName == null) throw new InvalidOperationException("Pas d'installateur dans cette release.");
        var dir = Path.Combine(Path.GetTempPath(), "LanppartVocal-update");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Path.GetFileName(u.InstallerName));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(15));
        using var resp = await Download.GetAsync(u.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? u.InstallerSize;

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long done = 0;
        int lastPct = -1;
        await using (var src = await resp.Content.ReadAsStreamAsync(cts.Token))
        await using (var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
        {
            var buf = new byte[1 << 16];
            int n;
            while ((n = await src.ReadAsync(buf, cts.Token)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), cts.Token);
                sha.AppendData(buf, 0, n);
                done += n;
                int pct = total > 0 ? (int)(done * 100 / total) : 0;
                if (pct != lastPct) { lastPct = pct; progress.Report(pct); }
            }
        }

        if (u.InstallerSize > 0 && done != u.InstallerSize)
        {
            TryDelete(file);
            throw new IOException("Téléchargement incomplet.");
        }
        if (u.Sha256 != null && !Convert.ToHexString(sha.GetHashAndReset()).Equals(u.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(file);
            throw new IOException("Fichier corrompu (empreinte SHA-256 différente).");
        }
        return file;
    }

    /// <summary>Lance l'installateur (demande les droits admin). Renvoie false si l'utilisateur a refusé l'élévation.</summary>
    public static bool RunInstaller(string file)
    {
        try
        {
            // /SILENT : reprend le dossier d'installation actuel, affiche seulement la progression, puis relance l'appli.
            Process.Start(new ProcessStartInfo(file, "/SILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; } // UAC refusé
    }

    public static void OpenPage(string url)
    {
        if (!url.StartsWith($"https://github.com/{Repo}/", StringComparison.OrdinalIgnoreCase)) url = ReleasesUrl;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    public static bool TryParseVersion(string tag, out Version v)
    {
        v = new Version(0, 0);
        var s = tag.Trim().TrimStart('v', 'V');
        int end = 0;
        while (end < s.Length && (char.IsDigit(s[end]) || s[end] == '.')) end++;
        var parts = s[..end].Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 4) return false;
        var n = new int[4];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], out n[i])) return false;
        v = new Version(n[0], n[1], n[2], n[3]);
        return true;
    }

    private static Version Norm(Version v) => new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    private static string Format(Version v) =>
        v.Revision > 0 ? v.ToString(4) : v.Build > 0 ? v.ToString(3) : v.ToString(2);

    private static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static void TryDelete(string f) { try { File.Delete(f); } catch { } }
}
