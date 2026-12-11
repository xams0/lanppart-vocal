using System.Runtime.InteropServices;
using System.Text.Json;
using LanppartVocal.Audio;
using LanppartVocal.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LanppartVocal;

/// <summary>Fenêtre hôte : l'interface est en HTML/CSS (dossier wwwroot) servie localement, sans internet.</summary>
public sealed class MainForm : Form
{
    private const string Host = "lanppart.local";
    private readonly VoiceEngine _engine;
    private readonly string _profile;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x31, 0x33, 0x38) };
    private readonly System.Windows.Forms.Timer _stateTimer = new() { Interval = 66 };
    private bool _ready;
    private UpdateInfo? _update;
    private bool _updateBusy, _autoChecked;
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public MainForm(VoiceEngine engine, string profile)
    {
        _engine = engine;
        _profile = profile;
        Text = profile == "default" ? "Lanppart Vocal" : $"Lanppart Vocal ({profile})";
        Width = 1280; Height = 780;
        MinimumSize = new Size(960, 540);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(0x1e, 0x1f, 0x22);
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        Controls.Add(_web);
        _stateTimer.Tick += (_, _) => PushState();
        _engine.ChatReceived += m => { if (IsHandleCreated) BeginInvoke(() => Post(new { type = "chat", message = m })); };
        _engine.Moved += (who, ch) => { if (IsHandleCreated) BeginInvoke(() => Post(new { type = "toast", message = $"{who} t'a déplacé dans {ch}" })); };
        Load += async (_, _) => await InitWebAsync();
        FormClosing += (_, _) => _stateTimer.Stop();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); // barre de titre sombre
    }

    private async Task InitWebAsync()
    {
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LanppartVocal", "WebView2-" + _profile);
        var opts = new CoreWebView2EnvironmentOptions(
            "--disable-background-networking --disable-component-update --disable-sync --no-pings " +
            "--disable-domain-reliability --disable-features=msSmartScreenProtection,Translate,AutofillServerCommunication");
        var env = await CoreWebView2Environment.CreateAsync(null, dataDir, opts);
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        bool dev = Environment.GetCommandLineArgs().Contains("--dev");
        core.Settings.AreDevToolsEnabled = dev;
        core.Settings.AreDefaultContextMenusEnabled = dev;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.Deny);
        // Aucune navigation hors de l'app.
        core.NavigationStarting += (_, a) => { if (!a.Uri.StartsWith($"https://{Host}/")) a.Cancel = true; };
        core.NewWindowRequested += (_, a) => a.Handled = true;
        core.WebMessageReceived += (_, a) => OnMessage(a.TryGetWebMessageAsString());
        core.Navigate($"https://{Host}/index.html");
    }

    private void Post(object o)
    {
        if (!_ready) return;
        try { _web.CoreWebView2?.PostWebMessageAsString(JsonSerializer.Serialize(o, JsonOpts)); } catch { }
    }

    private long _lastDump;
    private readonly bool _debugState = Environment.GetCommandLineArgs().Contains("--debug-state");

    private void PushState()
    {
        Post(new { type = "state", state = _engine.Snapshot() });
        // Diagnostic : écrit l'état moteur sur disque une fois par seconde.
        if (_debugState && Environment.TickCount64 - _lastDump > 1000)
        {
            _lastDump = Environment.TickCount64;
            try
            {
                var f = Path.Combine(Path.GetDirectoryName(_engine.Settings.FilePath)!, $"state.{_profile}.json");
                File.WriteAllText(f, JsonSerializer.Serialize(_engine.Snapshot(), new JsonSerializerOptions(JsonOpts) { WriteIndented = true }));
            }
            catch { }
        }
    }

    private void SendInit()
    {
        var s = _engine.Settings;
        Post(new
        {
            type = "init",
            settings = s,
            devices = new { inputs = AudioDevices.List(true), outputs = AudioDevices.List(false) },
            chat = _engine.ChatHistory(),
            state = _engine.Snapshot(),
            version = Updater.CurrentText,
            teams = Teams.All.Select(t => new { id = t.Id, name = t.Name, color = t.Color }),
            openSettings = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--ui-settings="))?.Split('=')[1]
        });
    }

    private void OnMessage(string? json)
    {
        if (json == null) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string cmd = r.GetProperty("cmd").GetString() ?? "";
            switch (cmd)
            {
                case "ready":
                    _ready = true;
                    SendInit();
                    _stateTimer.Start();
                    if (_update != null) PostUpdate();
                    if (!_autoChecked && _engine.Settings.CheckUpdates) { _autoChecked = true; _ = CheckUpdateAsync(false); }
                    break;
                case "checkUpdate": _ = CheckUpdateAsync(true); break;
                case "installUpdate": _ = InstallUpdateAsync(); break;
                case "openUpdatePage": Updater.OpenPage(_update?.PageUrl ?? Updater.ReleasesUrl); break;
                case "join": Report(_engine.Join(r.GetProperty("channel").GetString())); break;
                case "leave": _engine.Join(null); break;
                case "renameChannel": Report(_engine.RenameChannel(r.GetProperty("id").GetString() ?? "", r.GetProperty("name").GetString() ?? "")); break;
                case "deleteChannel": Report(_engine.DeleteChannel(r.GetProperty("id").GetString() ?? "")); break;
                case "lockChannel": Report(_engine.SetChannelLock(r.GetProperty("id").GetString() ?? "", r.GetProperty("value").GetBoolean())); break;
                case "move": Report(_engine.MoveUser(r.GetProperty("user").GetUInt32(), r.GetProperty("channel").GetString() ?? "")); break;
                case "mute": _engine.SetMuted(r.GetProperty("value").GetBoolean()); break;
                case "deafen": _engine.SetDeafened(r.GetProperty("value").GetBoolean()); break;
                case "createChannel": Report(_engine.CreateChannel(r.GetProperty("name").GetString() ?? "")); break;
                case "chat": _engine.SendChat(r.GetProperty("text").GetString() ?? ""); break;
                case "peerVolume": _engine.SetPeerVolume(r.GetProperty("id").GetUInt32(), (float)r.GetProperty("value").GetDouble()); break;
                case "peerMute": _engine.SetPeerMute(r.GetProperty("id").GetUInt32(), r.GetProperty("value").GetBoolean()); break;
                case "loopback": _engine.SetLoopback(r.GetProperty("value").GetBoolean()); break;
                case "devices":
                    Post(new { type = "devices", devices = new { inputs = AudioDevices.List(true), outputs = AudioDevices.List(false) } });
                    break;
                case "settings":
                    ApplySettings(r.GetProperty("values"));
                    Post(new { type = "settings", settings = _engine.Settings });
                    break;
            }
        }
        catch (Exception ex)
        {
            Post(new { type = "error", message = ex.Message });
        }
    }

    private void ApplySettings(JsonElement v)
    {
        _engine.ApplySettings(s =>
        {
            foreach (var p in v.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "name": s.Name = Clean(p.Value.GetString(), 32) ?? s.Name; break;
                    case "color": s.Color = Clean(p.Value.GetString(), 9) ?? s.Color; break;
                    case "inputDeviceId": s.InputDeviceId = p.Value.GetString(); break;
                    case "outputDeviceId": s.OutputDeviceId = p.Value.GetString(); break;
                    case "lowLatencyEngine": s.LowLatencyEngine = p.Value.GetBoolean(); break;
                    case "exclusiveCapture": s.ExclusiveCapture = p.Value.GetBoolean(); break;
                    case "exclusiveRender": s.ExclusiveRender = p.Value.GetBoolean(); break;
                    case "codec": s.Codec = p.Value.GetString() == "opus" ? "opus" : "pcm"; break;
                    case "opusBitrate": s.OpusBitrate = p.Value.GetInt32(); break;
                    case "noiseSuppression": s.NoiseSuppression = p.Value.GetBoolean(); break;
                    case "jitterBaseMs": s.JitterBaseMs = Math.Clamp(p.Value.GetDouble(), 0, 40); break;
                    case "inputMode": s.InputMode = p.Value.GetString() == "ptt" ? "ptt" : "vad"; break;
                    case "pttKey": s.PttKey = p.Value.GetInt32(); break;
                    case "pttKeyName": s.PttKeyName = Clean(p.Value.GetString(), 24) ?? s.PttKeyName; break;
                    case "pttReleaseMs": s.PttReleaseMs = Math.Clamp(p.Value.GetDouble(), 0, 1000); break;
                    case "vadThresholdDb": s.VadThresholdDb = Math.Clamp(p.Value.GetDouble(), -100, 0); break;
                    case "inputGain": s.InputGain = Math.Clamp(p.Value.GetDouble(), 0, 4); break;
                    case "outputVolume": s.OutputVolume = Math.Clamp(p.Value.GetDouble(), 0, 2); break;
                    case "checkUpdates": s.CheckUpdates = p.Value.GetBoolean(); break;
                    case "setupDone": s.SetupDone = p.Value.GetBoolean(); break;
                    case "team": s.Team = Teams.Get(p.Value.GetString())?.Id ?? s.Team; break;
                }
            }
        });
    }

    private void Report(string? error)
    {
        if (error != null) Post(new { type = "error", message = error });
    }

    // ---------- Mises à jour ----------
    // Tout se passe sur le thread UI via await (pas de travail lourd) ; le moteur audio n'est jamais touché.

    private void PostUpdate() => Post(new
    {
        type = "update", status = "available", version = _update!.Version, name = _update.Name, notes = _update.Notes,
        hasInstaller = _update.InstallerUrl != null, sizeMb = Math.Round(_update.InstallerSize / 1048576.0, 1)
    });

    private async Task CheckUpdateAsync(bool manual)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        try
        {
            if (!manual) await Task.Delay(4000); // laisse l'audio et l'interface démarrer d'abord
            if (manual) Post(new { type = "update", status = "checking" });
            _update = await Updater.CheckAsync();
            if (_update != null) PostUpdate();
            else if (manual) Post(new { type = "update", status = "none" });
        }
        catch
        {
            // Hors ligne (normal en LAN) : silencieux sauf si l'utilisateur a demandé la vérification.
            if (manual) Post(new { type = "update", status = "error", message = "GitHub injoignable : pas d'accès à internet ?" });
        }
        finally { _updateBusy = false; }
    }

    private async Task InstallUpdateAsync()
    {
        if (_updateBusy || _update == null) return;
        if (_update.InstallerUrl == null) { Updater.OpenPage(_update.PageUrl); return; }
        _updateBusy = true;
        try
        {
            var progress = new Progress<int>(pct => Post(new { type = "update", status = "downloading", percent = pct }));
            var file = await Updater.DownloadAsync(_update, progress);
            Post(new { type = "update", status = "installing" });
            if (!Updater.RunInstaller(file))
            {
                Post(new { type = "update", status = "failed", message = "Installation annulée (droits administrateur refusés)." });
                PostUpdate();
                return;
            }
            // L'installateur remplace l'exe puis relance l'appli : on libère le micro et les fichiers.
            await Task.Delay(500);
            Close();
        }
        catch (Exception ex)
        {
            Post(new { type = "update", status = "failed", message = "Mise à jour impossible : " + ex.Message });
            PostUpdate();
        }
        finally { _updateBusy = false; }
    }

    private static string? Clean(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length > max ? s[..max] : s;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _stateTimer.Dispose(); _web.Dispose(); }
        base.Dispose(disposing);
    }
}
