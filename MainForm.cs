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
    private const string ImgHost = "img.lanppart.local";
    private readonly Notifier _notifier = new();
    private string? _uiTextView; // salon textuel affiché dans l'interface (null = vue vocale)
    public static bool RestartRequested;
    private UpdateInfo? _update;
    private string? _stagedVersion;
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 30 * 60 * 1000 };
    private const long BackgroundBytesPerSecond = 512 * 1024; // ~4 Mbit/s : ne fait pas laguer les parties
    private bool _updateBusy, _autoChecked;
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);

    public MainForm(VoiceEngine engine, string profile)
    {
        _engine = engine;
        _profile = profile;
        Text = profile == "default" ? "Lanppart Vocal" : $"Lanppart Vocal ({profile})";
        Width = 1280; Height = 780;
        MinimumSize = new Size(960, 540);
        StartPosition = FormStartPosition.CenterScreen;
        // --minimized : démarre réduite sans prendre le focus (lancement avec Windows, tests).
        if (_startMinimized) WindowState = FormWindowState.Minimized;
        BackColor = Color.FromArgb(0x1e, 0x1f, 0x22);
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        Controls.Add(_web);
        _stateTimer.Tick += (_, _) => PushState();
        _engine.ChatReceived += m => { if (IsHandleCreated) BeginInvoke(() => { Post(new { type = "chat", message = m }); OnIncomingChat(m.Ch, new List<ChatMessage> { m }); }); };
        _engine.ChatSynced += (ch, list) => { if (IsHandleCreated) BeginInvoke(() => { Post(new { type = "chatBatch", ch, messages = list }); OnIncomingChat(ch, list); }); };
        _engine.ImageReady += name => { if (IsHandleCreated) BeginInvoke(() => Post(new { type = "image", name })); };
        _engine.PeerLeftMyChannel += _ => _engine.PlayCue("leave");
        _engine.PeerJoinedMyChannel += (id, who, color, ch) => { if (IsHandleCreated) BeginInvoke(() => OnPeerJoined(id, who, color, ch)); };
        _engine.Moved += (who, ch) => { if (IsHandleCreated) BeginInvoke(() => Post(new { type = "toast", message = $"{who} t'a déplacé dans {ch}" })); };
        Load += async (_, _) => await InitWebAsync();
        _updateTimer.Tick += (_, _) => { if (_engine.Settings.CheckUpdates) _ = BackgroundUpdateAsync(false); };
        FormClosing += OnClosing;
        CreateTray();
        Shown += (_, _) => { if (_startMinimized) HideToTray(); };
        // Une 2e instance lancée (raccourci du Bureau…) demande à celle-ci de se montrer.
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName(profile));
        var waiter = new Thread(() =>
        {
            try { while (_showEvent.WaitOne() && !_quitting) if (IsHandleCreated) BeginInvoke(ShowFromTray); }
            catch { } // handle fermé à la sortie
        }) { IsBackground = true, Name = "show-request" };
        waiter.Start();
    }

    public static string ShowEventName(string profile) => @"Local\LanppartVocal-show-" + profile;
    private readonly EventWaitHandle _showEvent;

    // ---------- Zone de notification (icônes cachées, comme Discord) ----------

    private NotifyIcon? _tray;
    private ToolStripMenuItem? _trayMute, _trayDeafen;

    private void CreateTray()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false };
        var open = new ToolStripMenuItem("Ouvrir Lanppart Vocal", null, (_, _) => ShowFromTray()) { Font = new Font(menu.Font, FontStyle.Bold) };
        _trayMute = new ToolStripMenuItem("Couper le micro", null, (_, _) => { _engine.SetMuted(!_engine.Settings.Muted); PushState(); });
        _trayDeafen = new ToolStripMenuItem("Mode sourdine", null, (_, _) => { _engine.SetDeafened(!_engine.Settings.Deafened); PushState(); });
        var quit = new ToolStripMenuItem("Quitter Lanppart Vocal", null, (_, _) => Quit());
        menu.Items.AddRange(new ToolStripItem[] { open, new ToolStripSeparator(), _trayMute, _trayDeafen, new ToolStripSeparator(), quit });
        menu.Opening += (_, _) => { _trayMute.Checked = _engine.Settings.Muted; _trayDeafen.Checked = _engine.Settings.Deafened; };
        Icon? icon = null;
        try { using var big = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); if (big != null) icon = new Icon(big, SystemInformation.SmallIconSize); } catch { }
        _tray = new NotifyIcon
        {
            Icon = icon ?? SystemIcons.Application,
            Text = Text, // info-bulle au survol (63 caractères max)
            ContextMenuStrip = menu,
            Visible = true,
        };
        // Un clic gauche suffit à rouvrir (comme Discord) ; le clic droit ouvre le menu.
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
    }

    /// <summary>Cache la fenêtre : plus rien dans la barre des tâches, seule l'icône des icônes cachées reste.</summary>
    private void HideToTray()
    {
        Hide();
    }

    private void ShowFromTray()
    {
        if (_quitting) return;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private bool _quitting; // vraie fermeture demandée (Quitter, redémarrage pour MAJ)

    /// <summary>
    /// La croix (ou Alt+F4, ou « Fermer la fenêtre » dans la barre des tâches) cache l'appli dans les icônes cachées
    /// au lieu de quitter, si le réglage est actif. On quitte par le menu de l'icône ou Paramètres → Fenêtre.
    /// Arrêt de Windows, gestionnaire des tâches : jamais interceptés.
    /// </summary>
    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_quitting && e.CloseReason == CloseReason.UserClosing && _engine.Settings.CloseToTaskbar)
        {
            e.Cancel = true;
            // Popup d'avertissement seulement si la fenêtre est visible (pas quand on la ferme réduite).
            if (_ready && _engine.Settings.CloseHint && Visible && !IsIconic(Handle)) Post(new { type = "closeHint" });
            else HideToTray();
            return;
        }
        _quitting = true;
        _stateTimer.Stop();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } // pas d'icône fantôme
        try { _showEvent.Set(); } catch { } // libère le thread d'attente
    }

    private void Quit() { _quitting = true; Close(); }

    private static readonly bool _startMinimized = Environment.GetCommandLineArgs().Contains("--minimized");
    protected override bool ShowWithoutActivation => _startMinimized;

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
        // Images des salons textuels (cache local).
        core.SetVirtualHostNameToFolderMapping(ImgHost, _engine.Chat.ImageDir, CoreWebView2HostResourceAccessKind.DenyCors);
        core.SetVirtualHostNameToFolderMapping("av.lanppart.local", _engine.Avatars.Dir, CoreWebView2HostResourceAccessKind.DenyCors);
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

    private long _lastMinimizedPush;

    private void PushState()
    {
        // Appli réduite ou cachée (le joueur est en jeu) : 1 rafraîchissement par seconde au lieu de 15.
        if (!Visible || WindowState == FormWindowState.Minimized)
        {
            if (Environment.TickCount64 - _lastMinimizedPush < 1000) return;
            _lastMinimizedPush = Environment.TickCount64;
        }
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
            chats = _engine.ChatHistories(),
            state = _engine.Snapshot(),
            version = Updater.CurrentText,
            updatedFrom = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--updated-from="))?.Split('=')[1],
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
                    if (!_autoChecked)
                    {
                        _autoChecked = true;
                        _stagedVersion = Updater.FindStaged()?.Version;
                        _updateTimer.Start();
                        // Première vérification 2 min après le lancement (l'audio et le réseau d'abord).
                        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => BeginInvoke(() => { if (_engine.Settings.CheckUpdates) _ = BackgroundUpdateAsync(false); }));
                    }
                    PostUpdateState();
                    break;
                case "checkUpdate": _ = BackgroundUpdateAsync(true); break;
                case "restartNow": RestartRequested = true; Quit(); break;
                case "quit": Quit(); break;
                case "minimize": HideToTray(); break; // « Réduire » du popup de la croix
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
                case "chat": Report(_engine.SendChat(r.GetProperty("text").GetString() ?? "", r.GetProperty("ch").GetString() ?? "")); break;
                case "image":
                {
                    byte[] data;
                    try { data = Convert.FromBase64String(r.GetProperty("data").GetString() ?? ""); }
                    catch { Report("Image illisible."); break; }
                    Report(_engine.SendImage(data, r.GetProperty("ch").GetString() ?? ""));
                    break;
                }
                case "view": _uiTextView = r.TryGetProperty("ch", out var vch) && vch.ValueKind == JsonValueKind.String ? vch.GetString() : null; break;
                case "chatStats": PostChatStats(); break;
                case "avatar":
                {
                    string? def = r.TryGetProperty("def", out var dv) && dv.ValueKind == JsonValueKind.String ? dv.GetString() : null;
                    byte[]? data = null;
                    if (def == null && r.TryGetProperty("data", out var dd) && dd.ValueKind == JsonValueKind.String)
                    {
                        try { data = Convert.FromBase64String(dd.GetString() ?? ""); }
                        catch { Report("Image illisible."); break; }
                    }
                    var err = _engine.SetAvatar(def, data);
                    Report(err);
                    Post(new { type = "settings", settings = _engine.Settings });
                    break;
                }
                case "clearChat":
                    _engine.ClearChatCache();
                    Post(new { type = "chats", chats = _engine.ChatHistories() });
                    PostChatStats();
                    Post(new { type = "toast", message = "Cache des salons textuels vidé sur ce PC." });
                    break;
                case "testNotify":
                {
                    // Le test joue le son même si les sons sont coupés dans les paramètres (sauf sourdine).
                    string kind = r.GetProperty("kind").GetString() ?? "message";
                    bool sounds = _engine.Settings.NotifySounds;
                    _engine.Settings.NotifySounds = true;
                    _engine.PlayCue(kind);
                    _engine.Settings.NotifySounds = sounds;
                    if (kind == "join") _notifier.Show("Alex", "a rejoint Général (exemple)", "#3b82f6", AvatarStore.DefaultPath("d04"));
                    else if (kind == "message") _notifier.Show("Alex", "#général : Exemple de message", "#3b82f6");
                    else if (kind == "admin") _notifier.Show("Max", "#général : Message d'un Admin (exemple)", Teams.RainbowColor);
                    break;
                }
                case "peerVolume": _engine.SetPeerVolume(r.GetProperty("id").GetUInt32(), (float)r.GetProperty("value").GetDouble()); break;
                case "peerMute": _engine.SetPeerMute(r.GetProperty("id").GetUInt32(), r.GetProperty("value").GetBoolean()); break;
                case "loopback": _engine.SetLoopback(r.GetProperty("value").GetBoolean()); break;
                case "devices":
                    Post(new { type = "devices", devices = new { inputs = AudioDevices.List(true), outputs = AudioDevices.List(false) } });
                    break;
                case "settings":
                {
                    var teamBefore = _engine.Settings.Team;
                    ApplySettings(r.GetProperty("values"));
                    Post(new { type = "settings", settings = _engine.Settings });
                    if (_engine.Settings.Team != teamBefore) Post(new { type = "chats", chats = _engine.ChatHistories() });
                    break;
                }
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
                    case "notifyJoin": s.NotifyJoin = p.Value.GetBoolean(); break;
                    case "notifyChat": s.NotifyChat = p.Value.GetBoolean(); break;
                    case "notifySounds": s.NotifySounds = p.Value.GetBoolean(); break;
                    case "closeToTaskbar": s.CloseToTaskbar = p.Value.GetBoolean(); break;
                    case "closeHint": s.CloseHint = p.Value.GetBoolean(); break;
                    case "team": s.Team = Teams.Get(p.Value.GetString())?.Id ?? s.Team; break;
                }
            }
        });
    }

    // ---------- Notifications ----------

    /// <summary>L'appli est au premier plan (le joueur la regarde) ?</summary>
    private bool AppActive => Visible && ActiveForm == this && WindowState != FormWindowState.Minimized;

    private static string TextChannelName(string ch) =>
        ch == ChatStore.General ? "#général" : "#" + (Teams.Get(ch.StartsWith("team-") ? ch[5..] : null)?.Name.ToLowerInvariant() ?? ch);

    private void OnPeerJoined(uint id, string who, string color, string channel)
    {
        _engine.PlayCue("join");
        if (_engine.Settings.NotifyJoin && !AppActive) _notifier.Show(who, $"a rejoint {channel}", color, _engine.AvatarFileOf(id));
    }

    /// <summary>
    /// Son + bulle pour les messages des autres, seulement dans un salon où j'ai déjà écrit.
    /// Un message récent d'un Admin est toujours signalé, avec son propre son.
    /// </summary>
    private void OnIncomingChat(string ch, List<ChatMessage> list)
    {
        uint me = _engine.Settings.UserId;
        long recent = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 120_000;
        var admin = list.Where(m => m.From != me && m.Ts > recent && _engine.IsAdmin(m.From)).ToList();
        var others = list.Where(m => m.From != me).ToList();
        bool spoken = _engine.Chat.HasSpoken(ch, me);
        if (admin.Count == 0 && (others.Count == 0 || !spoken)) return;
        if (admin.Count > 0 && !spoken) others = admin;
        bool active = AppActive;
        if (active && _uiTextView == ch) return; // déjà sous les yeux
        _engine.PlayCue(admin.Count > 0 ? "admin" : "message");
        if (!_engine.Settings.NotifyChat || active) return;
        var last = others[^1];
        if (others.Count == 1)
            _notifier.Show(last.Name, $"{TextChannelName(ch)} : {(string.IsNullOrWhiteSpace(last.Text) ? "📷 Image" : last.Text)}", last.Color, _engine.AvatarFileOf(last.From));
        else
            _notifier.Show($"{others.Count} nouveaux messages", TextChannelName(ch), last.Color);
    }

    private void PostChatStats()
    {
        var (msgs, imgs, bytes) = _engine.Chat.Stats();
        Post(new { type = "chatStats", messages = msgs, images = imgs, imagesMb = Math.Round(bytes / 1048576.0, 1) });
    }

    private void Report(string? error)
    {
        if (error != null) Post(new { type = "error", message = error });
    }

    // ---------- Mises à jour ----------
    // Tout se passe sur le thread UI via await (pas de travail lourd) ; le moteur audio n'est jamais touché.

    private void PostUpdateState()
    {
        if (_stagedVersion != null) Post(new { type = "update", status = "ready", version = _stagedVersion, notes = _update?.Notes ?? "" });
    }

    /// <summary>
    /// Vérifie GitHub et, s'il y a une nouvelle version, la télécharge en arrière-plan (débit limité) puis la prépare :
    /// elle sera installée au prochain lancement, sans rien demander. Manuel = depuis les paramètres, à pleine vitesse.
    /// </summary>
    private async Task BackgroundUpdateAsync(bool manual)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        try
        {
            if (manual) Post(new { type = "update", status = "checking" });
            _update = await Updater.CheckAsync();
            if (_update == null)
            {
                if (manual) Post(new { type = "update", status = _stagedVersion != null ? "ready" : "none", version = _stagedVersion });
                return;
            }
            if (_stagedVersion == _update.Version) { PostUpdateState(); return; }
            if (Updater.IsDevBuild || _update.Zip == null || !Updater.InstallDirWritable())
            {
                // Ancienne installation : l'installateur sera lancé au prochain démarrage.
                Post(new { type = "update", status = "next", version = _update.Version, notes = _update.Notes });
                return;
            }
            var info = _update;
            var progress = new Progress<int>(p => Post(new { type = "update", status = "downloading", version = info.Version, percent = p }));
            var zip = await Updater.DownloadAsync(info.Zip!, progress, manual ? 0 : BackgroundBytesPerSecond);
            await Task.Run(() => Updater.Stage(zip, info.Version));
            _stagedVersion = info.Version;
            PostUpdateState();
        }
        catch
        {
            // Hors ligne (normal en LAN) : silencieux sauf si l'utilisateur a demandé la vérification.
            if (manual) Post(new { type = "update", status = "error", message = "GitHub injoignable : pas d'accès à internet ?" });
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
        if (disposing) { _stateTimer.Dispose(); _updateTimer.Dispose(); _web.Dispose(); _tray?.Dispose(); _showEvent.Dispose(); }
        base.Dispose(disposing);
    }
}
