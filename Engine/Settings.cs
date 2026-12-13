using System.Text.Json;
using System.Text.Json.Serialization;

namespace LanppartVocal.Engine;

public sealed class AppSettings
{
    public uint UserId { get; set; }
    public string Name { get; set; } = Environment.UserName;
    public string Color { get; set; } = "#6d5dfc";

    public string? InputDeviceId { get; set; }
    public string? OutputDeviceId { get; set; }
    public bool LowLatencyEngine { get; set; } = true;
    /// <summary>Micro en mode exclusif (accès direct au pilote, ~2-3 ms au lieu de 10 ms).</summary>
    public bool ExclusiveCapture { get; set; } = true;
    /// <summary>Sortie en mode exclusif : latence minimale mais coupe le son des autres applis (jeu !).</summary>
    public bool ExclusiveRender { get; set; } = false;

    /// <summary>"pcm" (brut, latence minimale) ou "opus" (compressé, pour le Wi-Fi).</summary>
    public string Codec { get; set; } = "pcm";
    public int OpusBitrate { get; set; } = 96000;
    public bool NoiseSuppression { get; set; } = false;
    /// <summary>Marge initiale du tampon de réception, adaptée ensuite automatiquement.</summary>
    public double JitterBaseMs { get; set; } = 1.0;

    /// <summary>"vad" (détection de voix) ou "ptt" (push-to-talk).</summary>
    public string InputMode { get; set; } = "vad";
    public int PttKey { get; set; } = 0x56; // V
    public string PttKeyName { get; set; } = "V";
    public double PttReleaseMs { get; set; } = 20;
    public double VadThresholdDb { get; set; } = -50;
    public double InputGain { get; set; } = 1.0;
    public double OutputVolume { get; set; } = 1.0;

    public bool Muted { get; set; }
    public bool Deafened { get; set; }
    public string? LastChannel { get; set; }

    /// <summary>Équipe choisie au premier lancement (rouge, vert, bleu, jaune, blanc, noir, rose).</summary>
    public string? Team { get; set; }
    /// <summary>Photo de profil : d01..d10 (par défaut) ou empreinte.jpg/png (importée), null = initiale.</summary>
    public string? Avatar { get; set; }

    /// <summary>Salons vocaux répliqués sur le réseau (pierres tombales comprises).</summary>
    public List<VoiceChannel> VoiceChannels { get; set; } = new();

    /// <summary>Ancien format (1.0 / 1.1) : simples noms. Lu une fois pour la migration, plus jamais écrit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Channels { get; set; }
    public Dictionary<string, double> PeerVolumes { get; set; } = new();
    public HashSet<string> PeerMutes { get; set; } = new();

    public int DiscoveryPort { get; set; } = 47800;

    /// <summary>Vérifie au démarrage s'il existe une nouvelle version sur GitHub (silencieux sans internet).</summary>
    public bool CheckUpdates { get; set; } = true;

    /// <summary>Assistant de premier lancement terminé (pseudo, périphériques, profil de latence).</summary>
    public bool SetupDone { get; set; }

    /// <summary>Bulle quand quelqu'un entre dans mon salon vocal.</summary>
    public bool NotifyJoin { get; set; } = true;
    /// <summary>Bulle pour un message dans un salon textuel où j'ai déjà écrit.</summary>
    public bool NotifyChat { get; set; } = true;
    /// <summary>Petits sons (arrivée dans le salon, message), joués dans le casque avec la voix.</summary>
    public bool NotifySounds { get; set; } = true;

    /// <summary>La croix réduit la fenêtre dans la barre des tâches au lieu de quitter (le vocal continue).</summary>
    public bool CloseToTaskbar { get; set; } = true;
    /// <summary>Prévenir (popup) quand la croix réduit au lieu de fermer.</summary>
    public bool CloseHint { get; set; } = true;

    [JsonIgnore] public string FilePath { get; private set; } = "";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppSettings Load(string profile)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanppartVocal");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, profile == "default" ? "settings.json" : $"settings.{profile}.json");
        AppSettings s;
        try { s = File.Exists(file) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file)) ?? new() : new(); }
        catch { s = new(); }
        s.FilePath = file;
        if (s.UserId == 0) s.UserId = (uint)Random.Shared.NextInt64(1, uint.MaxValue);
        if (s.VoiceChannels.Count == 0)
        {
            s.VoiceChannels = ChannelBook.Defaults();
            if (s.Channels != null) s.VoiceChannels.AddRange(ChannelBook.FromLegacy(s.Channels));
        }
        s.VoiceChannels.RemoveAll(c => !c.IsValid());
        if (!s.VoiceChannels.Any(c => c.Id == ChannelBook.GeneralId)) s.VoiceChannels.Insert(0, ChannelBook.Defaults()[0]);
        // 1.4 : salon Admin ajouté aux listes existantes (version 0 : toute modification venue du réseau l'emporte).
        if (!s.VoiceChannels.Any(c => c.Id == ChannelBook.AdminChannelId)) s.VoiceChannels.Add(ChannelBook.AdminChannel(Teams.All.Length));
        s.Channels = null;
        if (Teams.Get(s.Team) == null) s.Team = null;
        s.Save();
        return s;
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts)); } catch { }
    }
}
