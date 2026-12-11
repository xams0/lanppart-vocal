using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace LanppartVocal;

public sealed record UpdateAsset(string Url, string Name, long Size, string? Sha256);

public sealed record UpdateInfo(string Version, string Name, string Notes, string PageUrl, UpdateAsset? Setup, UpdateAsset? Zip);

/// <summary>
/// Mises à jour automatiques, façon Discord : rien n'est demandé à l'utilisateur.
///  - au lancement : une version déjà téléchargée est appliquée tout de suite ; sinon on interroge GitHub
///    (2,5 s max) et, s'il y a mieux, on télécharge avec une petite fenêtre de progression puis on relance ;
///  - pendant que l'appli tourne : vérification toutes les 30 min, téléchargement en arrière-plan à débit
///    limité (pour ne pas faire laguer les parties), installation au lancement suivant. Jamais de redémarrage
///    en pleine partie.
/// L'appli se remplace elle-même (dossier rendu modifiable par l'installateur 1.4+) : pas de demande admin.
/// Anciennes installations sans ce droit : l'installateur est lancé en mode très silencieux (UAC une fois).
/// </summary>
internal static class Updater
{
    public const string Repo = "xams0/lanppart-vocal";
    public const string ReleasesUrl = $"https://github.com/{Repo}/releases";

    public static Version Current { get; } = Norm(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0));
    public static string CurrentText => Format(Current);

    private static readonly HttpClient Api = NewClient(TimeSpan.FromSeconds(8));
    private static readonly HttpClient Download = NewClient(Timeout.InfiniteTimeSpan);

    public static string AppDir => AppContext.BaseDirectory;
    private static string ExePath => Environment.ProcessPath ?? Path.Combine(AppDir, "LanppartVocal.exe");
    private static string WorkDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LanppartVocal", "update");

    /// <summary>Build de développement (dotnet build) : on ne s'auto-remplace jamais.</summary>
    public static bool IsDevBuild => File.Exists(Path.Combine(AppDir, "LanppartVocal.dll"));

    private static HttpClient NewClient(TimeSpan timeout)
    {
        var h = new HttpClient { Timeout = timeout };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LanppartVocal", CurrentText));
        return h;
    }

    // ------------------------------------------------------------------ Vérification

    /// <summary>Renvoie la mise à jour disponible, null si on est à jour. Lève une exception si GitHub est injoignable.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var resp = await Api.SendAsync(req, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var r = doc.RootElement;

        string tag = Str(r, "tag_name") ?? "";
        if (!TryParseVersion(tag, out var latest) || latest <= Current) return null;

        UpdateAsset? setup = null, zip = null;
        if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var n = Str(a, "name") ?? "";
                var url = Str(a, "browser_download_url");
                // Le téléchargement ne doit venir que des releases de ce dépôt.
                if (url == null || !url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase)) continue;
                long size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var l) ? l : 0;
                var digest = Str(a, "digest");
                string? sha = digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : null;
                var asset = new UpdateAsset(url, n, size, sha);
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && n.Contains("Setup", StringComparison.OrdinalIgnoreCase)) setup ??= asset;
                else if (n.EndsWith("-portable.zip", StringComparison.OrdinalIgnoreCase)) zip ??= asset;
            }
        }

        string page = Str(r, "html_url") ?? ReleasesUrl;
        if (!page.StartsWith($"https://github.com/{Repo}/", StringComparison.OrdinalIgnoreCase)) page = ReleasesUrl;
        string notes = Str(r, "body") ?? "";
        if (notes.Length > 2000) notes = notes[..2000] + "…";
        return new UpdateInfo(Format(latest), Str(r, "name") ?? tag, notes, page, setup, zip);
    }

    // ------------------------------------------------------------------ Téléchargement

    /// <summary>
    /// Télécharge un fichier de la release et vérifie taille + SHA-256.
    /// bytesPerSecond > 0 : débit limité (téléchargement en arrière-plan pendant les parties).
    /// </summary>
    public static async Task<string> DownloadAsync(UpdateAsset a, IProgress<int>? progress, long bytesPerSecond = 0, CancellationToken ct = default)
    {
        Directory.CreateDirectory(WorkDir);
        var file = Path.Combine(WorkDir, Path.GetFileName(a.Name));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(bytesPerSecond > 0 ? 60 : 15));
        using var resp = await Download.GetAsync(a.Url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? a.Size;

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long done = 0;
        int lastPct = -1;
        var sw = Stopwatch.StartNew();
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
                if (pct != lastPct) { lastPct = pct; progress?.Report(pct); }
                if (bytesPerSecond > 0)
                {
                    double ahead = done / (double)bytesPerSecond - sw.Elapsed.TotalSeconds;
                    if (ahead > 0.02) await Task.Delay(TimeSpan.FromSeconds(ahead), cts.Token);
                }
            }
        }

        if (a.Size > 0 && done != a.Size) { TryDelete(file); throw new IOException("Téléchargement incomplet."); }
        if (a.Sha256 != null && !Convert.ToHexString(sha.GetHashAndReset()).Equals(a.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(file);
            throw new IOException("Fichier corrompu (empreinte SHA-256 différente).");
        }
        return file;
    }

    // ------------------------------------------------------------------ Préparation et application

    /// <summary>Décompresse la version portable dans un dossier d'attente et vérifie son contenu et son numéro.</summary>
    public static string Stage(string zipFile, string version)
    {
        var dir = Path.Combine(WorkDir, "v" + version);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        ZipFile.ExtractToDirectory(zipFile, dir); // refuse les chemins qui sortent du dossier
        TryDelete(zipFile);
        if (!IsValidStage(dir, out var v) || Format(v) != version)
        {
            Directory.Delete(dir, true);
            throw new InvalidDataException("Archive de mise à jour invalide.");
        }
        return dir;
    }

    private static bool IsValidStage(string dir, out Version v)
    {
        v = new Version(0, 0);
        var exe = Path.Combine(dir, "LanppartVocal.exe");
        if (!File.Exists(exe) || !File.Exists(Path.Combine(dir, "wwwroot", "index.html"))) return false;
        var pv = FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "";
        return TryParseVersion(pv.Split('+')[0], out v);
    }

    /// <summary>Version déjà téléchargée et plus récente que celle-ci, prête à être appliquée.</summary>
    public static (string Dir, string Version)? FindStaged()
    {
        if (!Directory.Exists(WorkDir)) return null;
        (string, Version)? best = null;
        foreach (var d in Directory.EnumerateDirectories(WorkDir, "v*"))
            if (IsValidStage(d, out var v) && v > Current && (best == null || v > best.Value.Item2)) best = (d, v);
        return best == null ? null : (best.Value.Item1, Format(best.Value.Item2));
    }

    /// <summary>Peut-on remplacer nos propres fichiers sans droits admin ?</summary>
    public static bool InstallDirWritable()
    {
        try
        {
            var probe = Path.Combine(AppDir, ".write-test-" + Environment.ProcessId);
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Lance la nouvelle version depuis son dossier d'attente : elle attend la fin de ce processus, se copie
    /// dans le dossier de l'appli puis relance l'appli. (Une appli .NET « fichier unique » relit son propre
    /// exe pendant qu'elle tourne : elle ne peut pas se remplacer elle-même.)
    /// </summary>
    public static bool LaunchApplier(string stageDir, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(Path.Combine(stageDir, "LanppartVocal.exe")) { UseShellExecute = false, WorkingDirectory = stageDir };
        foreach (var a in new[] { "--apply-update", AppDir, Environment.ProcessId.ToString(), CurrentText }) psi.ArgumentList.Add(a);
        foreach (var a in args.Where(a => !a.StartsWith("--updated-from="))) psi.ArgumentList.Add(a);
        try { Process.Start(psi)?.Dispose(); return true; } catch { return false; }
    }

    /// <summary>Mode « applicateur » : --apply-update dossierAppli pid versionPrécédente [arguments d'origine…]</summary>
    public static int RunApplier(string[] args)
    {
        string appDir = args[1], from = args[3];
        var rest = args.Skip(4).ToList();
        string target = Path.Combine(appDir, "LanppartVocal.exe");
        if (!File.Exists(target)) return 1;
        try { if (int.TryParse(args[2], out int pid)) using (var p = Process.GetProcessById(pid)) p.WaitForExit(15000); } catch { }

        bool ok = false;
        for (int i = 0; i < 10 && !ok; i++)
        {
            try { CopyInto(AppDir, appDir); ok = true; }
            catch { Thread.Sleep(500); }
        }
        var psi = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = appDir };
        foreach (var a in rest) psi.ArgumentList.Add(a);
        if (ok) psi.ArgumentList.Add("--updated-from=" + from);
        try { Process.Start(psi)?.Dispose(); } catch { return 1; }
        return ok ? 0 : 1;
    }

    /// <summary>Copie l'exe et l'interface de la nouvelle version dans le dossier de l'appli, avec retour arrière en cas d'erreur.</summary>
    private static void CopyInto(string stageDir, string appDir)
    {
        string exe = Path.Combine(appDir, "LanppartVocal.exe"), oldExe = exe + ".old";
        string web = Path.Combine(appDir, "wwwroot"), oldWeb = web + ".old";
        TryDelete(oldExe);
        if (Directory.Exists(oldWeb)) Directory.Delete(oldWeb, true);

        File.Move(exe, oldExe);
        bool webMoved = false;
        try
        {
            File.Copy(Path.Combine(stageDir, "LanppartVocal.exe"), exe);
            if (Directory.Exists(web)) { Directory.Move(web, oldWeb); webMoved = true; }
            CopyDir(Path.Combine(stageDir, "wwwroot"), web);
            foreach (var f in new[] { "LISEZ-MOI.txt", "autoriser-pare-feu.cmd" })
            {
                var src = Path.Combine(stageDir, f);
                var dst = Path.Combine(appDir, f);
                if (File.Exists(src) && (f == "LISEZ-MOI.txt" || File.Exists(dst))) File.Copy(src, dst, true);
            }
        }
        catch
        {
            TryDelete(exe);
            File.Move(oldExe, exe);
            if (webMoved)
            {
                if (Directory.Exists(web)) Directory.Delete(web, true);
                Directory.Move(oldWeb, web);
            }
            throw;
        }
        TryDelete(oldExe);
        try { if (Directory.Exists(oldWeb)) Directory.Delete(oldWeb, true); } catch { }
    }

    /// <summary>Après une mise à jour : supprime l'ancien exe, l'ancienne interface et les fichiers d'attente périmés.</summary>
    public static void Cleanup()
    {
        TryDelete(ExePath + ".old");
        try { var w = Path.Combine(AppDir, "wwwroot.old"); if (Directory.Exists(w)) Directory.Delete(w, true); } catch { }
        try
        {
            if (!Directory.Exists(WorkDir)) return;
            foreach (var d in Directory.EnumerateDirectories(WorkDir, "v*"))
                if (!IsValidStage(d, out var v) || v <= Current) try { Directory.Delete(d, true); } catch { }
            foreach (var f in Directory.EnumerateFiles(WorkDir)) TryDelete(f);
        }
        catch { }
    }

    /// <summary>Relance l'appli (nouvelle version) avec les mêmes arguments.</summary>
    public static void Restart(IEnumerable<string> args, string? updatedFrom = null)
    {
        var list = args.Where(a => !a.StartsWith("--updated-from=")).ToList();
        if (updatedFrom != null) list.Add("--updated-from=" + updatedFrom);
        var psi = new ProcessStartInfo(ExePath) { UseShellExecute = false };
        foreach (var a in list) psi.ArgumentList.Add(a);
        Process.Start(psi);
    }

    /// <summary>Installateur Inno Setup très silencieux (anciennes installations sans droit d'écriture). Renvoie false si l'UAC est refusé.</summary>
    public static bool RunInstaller(string file)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; }
    }

    public static void OpenPage(string url)
    {
        if (!url.StartsWith($"https://github.com/{Repo}/", StringComparison.OrdinalIgnoreCase)) url = ReleasesUrl;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    // ------------------------------------------------------------------ Outils

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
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

/// <summary>Mise à jour au lancement, avant d'ouvrir le micro et la fenêtre principale.</summary>
internal static class StartupUpdate
{
    /// <summary>Renvoie true si l'appli a été mise à jour et relancée (le processus actuel doit s'arrêter).</summary>
    public static bool Run(string[] args)
    {
        Updater.Cleanup();
        if (Updater.IsDevBuild) return false;
        bool canSelf = Updater.InstallDirWritable();

        // 1. Version déjà téléchargée en arrière-plan : application immédiate (une seconde).
        var staged = Updater.FindStaged();
        if (staged != null && canSelf) return Apply(staged.Value.Dir, args);

        // 2. Vérification rapide en ligne (sans internet, comme en LAN, ça échoue tout de suite).
        UpdateInfo? info;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2.5));
            info = Task.Run(() => Updater.CheckAsync(cts.Token)).GetAwaiter().GetResult();
        }
        catch { return false; }
        if (info == null) return false;

        if (canSelf && info.Zip != null)
        {
            var dir = UpdateSplash.Run($"Mise à jour vers la version {info.Version}…", async (p, ct) =>
                Updater.Stage(await Updater.DownloadAsync(info.Zip, p, 0, ct), info.Version));
            return dir != null && Apply(dir, args);
        }
        if (info.Setup != null)
        {
            var file = UpdateSplash.Run($"Mise à jour vers la version {info.Version}…", (p, ct) => Updater.DownloadAsync(info.Setup, p, 0, ct));
            return file != null && Updater.RunInstaller(file); // l'installateur relance l'appli à la fin
        }
        return false;
    }

    private static bool Apply(string dir, string[] args) => Updater.LaunchApplier(dir, args);
}

/// <summary>Petite fenêtre de progression affichée seulement quand une mise à jour est téléchargée au lancement.</summary>
internal sealed class UpdateSplash : Form
{
    private readonly Label _text = new() { AutoSize = false, Dock = DockStyle.Top, Height = 40, TextAlign = ContentAlignment.BottomLeft, ForeColor = Color.FromArgb(0xf2, 0xf3, 0xf5), Font = new Font("Segoe UI Semibold", 11f), Padding = new Padding(16, 0, 16, 0) };
    private readonly ProgressBar _bar = new() { Dock = DockStyle.Bottom, Height = 6, Maximum = 100, Style = ProgressBarStyle.Continuous };

    private UpdateSplash(string text)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(380, 96);
        BackColor = Color.FromArgb(0x2b, 0x2d, 0x31);
        ShowInTaskbar = true;
        Text = "Lanppart Vocal";
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        _text.Text = text;
        var sub = new Label { AutoSize = false, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(0x94, 0x9b, 0xa4), Font = new Font("Segoe UI", 9f), Padding = new Padding(16, 4, 16, 0), Text = "Lanppart Vocal redémarre tout seul à la fin." };
        Controls.Add(sub);
        Controls.Add(_text);
        Controls.Add(_bar);
    }

    // Ne vole jamais le focus (si un jeu est déjà au premier plan).
    protected override bool ShowWithoutActivation => true;

    public static T? Run<T>(string text, Func<IProgress<int>, CancellationToken, Task<T>> work) where T : class
    {
        T? result = null;
        using var f = new UpdateSplash(text);
        using var cts = new CancellationTokenSource();
        f.FormClosing += (_, _) => cts.Cancel();
        f.Shown += async (_, _) =>
        {
            var progress = new Progress<int>(p => f._bar.Value = Math.Clamp(p, 0, 100));
            try { result = await Task.Run(() => work(progress, cts.Token)); }
            catch { result = null; }
            f.Close();
        };
        Application.Run(f);
        return result;
    }
}
