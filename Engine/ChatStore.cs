using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LanppartVocal.Engine;

/// <summary>Message d'un salon textuel. Img = "sha256.ext" d'une image stockée dans le cache local.</summary>
public sealed record ChatMessage(string Id, uint From, string Name, string Color, string Text, long Ts,
    string Ch = ChatStore.General, string? Img = null);

/// <summary>
/// Historique des salons textuels, enregistré sur le disque de chaque PC (un fichier JSONL par salon
/// + un dossier d'images). Les PC se resynchronisent entre eux : tant qu'un PC qui a vu un message
/// garde son cache, le message survit. Vider le cache ne touche que ce PC : les messages antérieurs
/// ne sont plus jamais redemandés (date « since » par salon).
/// </summary>
public sealed partial class ChatStore
{
    public const string General = "general";
    public const int MaxPerChannel = 3000;
    public const int MaxImageBytes = 10 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new();

    private readonly object _lock = new();
    private readonly string _dir;
    private readonly string _stateFile;
    private readonly Dictionary<string, Chan> _chans = new();
    private Dictionary<string, long> _since = new();
    public string ImageDir { get; }

    private sealed class Chan
    {
        public readonly List<ChatMessage> Msgs = new();
        public readonly HashSet<string> Ids = new();
        public ulong Xor;
    }

    [GeneratedRegex("^[0-9a-f]{16,32}$")] private static partial Regex IdRx();
    [GeneratedRegex("^[0-9a-f]{64}\\.(png|jpg|gif|webp)$")] private static partial Regex ImgRx();

    public ChatStore(string dir)
    {
        _dir = dir;
        ImageDir = Path.Combine(dir, "images");
        Directory.CreateDirectory(ImageDir);
        _stateFile = Path.Combine(dir, "state.json");
        try { if (File.Exists(_stateFile)) _since = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(_stateFile)) ?? new(); }
        catch { _since = new(); }
    }

    // ------------------------------------------------------------------ Salons et droits

    public static string TeamChannel(string team) => "team-" + team;
    public static bool IsChannel(string? ch) => ch == General || (ch != null && ch.StartsWith("team-") && Teams.Get(ch[5..]) != null);
    /// <summary>#général pour tous, le salon d'une équipe pour ses membres seulement.</summary>
    public static bool CanAccess(string? ch, string? team) => ch == General || (team != null && ch == TeamChannel(team));
    public static IEnumerable<string> ChannelsFor(string? team) => team == null ? new[] { General } : new[] { General, TeamChannel(team) };

    public static bool IsValidImageName(string? s) => s != null && ImgRx().IsMatch(s);

    public static bool IsValid(ChatMessage? m)
    {
        if (m == null || m.Id == null || !IdRx().IsMatch(m.Id) || !IsChannel(m.Ch)) return false;
        if (string.IsNullOrWhiteSpace(m.Name) || m.Name.Length > 32 || (m.Color?.Length ?? 0) > 9) return false;
        if ((m.Text?.Length ?? 0) > 2000) return false;
        if (m.Img != null && !IsValidImageName(m.Img)) return false;
        if (string.IsNullOrWhiteSpace(m.Text) && m.Img == null) return false;
        return m.Ts > 0 && m.Ts < DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds();
    }

    private static ulong IdHash(string id) => Convert.ToUInt64(id[..16], 16);

    // ------------------------------------------------------------------ Lecture / écriture

    private string FileOf(string ch) => Path.Combine(_dir, ch + ".jsonl");
    private long Since(string ch) => _since.TryGetValue(ch, out var s) ? s : 0;

    private Chan Get(string ch)
    {
        if (_chans.TryGetValue(ch, out var c)) return c;
        c = new Chan();
        _chans[ch] = c;
        var f = FileOf(ch);
        if (!File.Exists(f)) return c;
        int lines = 0;
        try
        {
            foreach (var line in File.ReadLines(f))
            {
                lines++;
                ChatMessage? m;
                try { m = JsonSerializer.Deserialize<ChatMessage>(line, Json); } catch { continue; }
                if (!IsValid(m) || m!.Ch != ch || m.Ts < Since(ch) || !c.Ids.Add(m.Id)) continue;
                c.Msgs.Add(m);
                c.Xor ^= IdHash(m.Id);
            }
        }
        catch { }
        c.Msgs.Sort((a, b) => a.Ts.CompareTo(b.Ts));
        if (Trim(c) || lines > c.Msgs.Count + 200) Rewrite(ch, c);
        return c;
    }

    private static bool Trim(Chan c)
    {
        int extra = c.Msgs.Count - MaxPerChannel;
        if (extra <= 0) return false;
        foreach (var m in c.Msgs.Take(extra)) { c.Ids.Remove(m.Id); c.Xor ^= IdHash(m.Id); }
        c.Msgs.RemoveRange(0, extra);
        return true;
    }

    private void Rewrite(string ch, Chan c)
    {
        try
        {
            var tmp = FileOf(ch) + ".tmp";
            File.WriteAllLines(tmp, c.Msgs.Select(m => JsonSerializer.Serialize(m, Json)));
            File.Move(tmp, FileOf(ch), true);
        }
        catch { }
    }

    /// <summary>Ajoute un message s'il est valide, nouveau et postérieur au dernier vidage. Renvoie true s'il est nouveau.</summary>
    public bool Add(ChatMessage m)
    {
        if (!IsValid(m)) return false;
        lock (_lock)
        {
            if (m.Ts < Since(m.Ch)) return false;
            var c = Get(m.Ch);
            if (!c.Ids.Add(m.Id)) return false;
            int i = c.Msgs.Count;
            while (i > 0 && c.Msgs[i - 1].Ts > m.Ts) i--;
            c.Msgs.Insert(i, m);
            c.Xor ^= IdHash(m.Id);
            if (Trim(c)) Rewrite(m.Ch, c);
            else try { File.AppendAllText(FileOf(m.Ch), JsonSerializer.Serialize(m, Json) + "\n"); } catch { }
            return true;
        }
    }

    /// <summary>Ce joueur a-t-il déjà écrit dans ce salon ?</summary>
    public bool HasSpoken(string ch, uint user) { lock (_lock) return Get(ch).Msgs.Any(m => m.From == user); }

    public List<ChatMessage> History(string ch) { lock (_lock) return Get(ch).Msgs.ToList(); }

    /// <summary>Empreinte du salon (nombre + XOR des ids) : deux PC qui ont la même ont les mêmes messages.</summary>
    public string Digest(string ch) { lock (_lock) { var c = Get(ch); return $"{c.Msgs.Count}:{c.Xor:x}"; } }

    public long SinceOf(string ch) { lock (_lock) return Since(ch); }

    public List<string> Ids(string ch) { lock (_lock) return Get(ch).Msgs.Select(m => m.Id).ToList(); }

    /// <summary>Nos messages (postérieurs à « since ») que l'autre n'a pas.</summary>
    public List<ChatMessage> Missing(string ch, IEnumerable<string> theirIds, long since)
    {
        var theirs = new HashSet<string>(theirIds);
        lock (_lock) return Get(ch).Msgs.Where(m => m.Ts >= since && !theirs.Contains(m.Id)).ToList();
    }

    /// <summary>Ids que l'autre a et pas nous.</summary>
    public List<string> Wanted(string ch, IEnumerable<string> theirIds)
    {
        lock (_lock) { var c = Get(ch); return theirIds.Where(id => !c.Ids.Contains(id)).Distinct().ToList(); }
    }

    public List<ChatMessage> ByIds(string ch, IEnumerable<string> ids, long since)
    {
        var want = new HashSet<string>(ids);
        lock (_lock) return Get(ch).Msgs.Where(m => m.Ts >= since && want.Contains(m.Id)).ToList();
    }

    // ------------------------------------------------------------------ Images

    public string ImagePath(string name) => Path.Combine(ImageDir, name);
    public bool HasImage(string name) => IsValidImageName(name) && File.Exists(ImagePath(name));

    /// <summary>Vérifie le type réel du fichier et l'enregistre sous son empreinte SHA-256. Renvoie son nom.</summary>
    public string SaveImage(byte[] data)
    {
        if (data.Length == 0 || data.Length > MaxImageBytes) throw new InvalidDataException("Image trop lourde (10 Mo maximum).");
        string ext = Sniff(data) ?? throw new InvalidDataException("Format d'image non pris en charge (PNG, JPEG, GIF ou WebP).");
        string name = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant() + "." + ext;
        var path = ImagePath(name);
        if (!File.Exists(path))
        {
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, true);
        }
        return name;
    }

    /// <summary>Image reçue d'un pair : acceptée seulement si son contenu correspond à son nom.</summary>
    public bool StoreReceivedImage(string name, byte[] data)
    {
        if (!IsValidImageName(name) || data.Length == 0 || data.Length > MaxImageBytes) return false;
        if (Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant() != name[..64] || Sniff(data) != name[65..]) return false;
        try
        {
            var tmp = ImagePath(name) + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, ImagePath(name), true);
            return true;
        }
        catch { return false; }
    }

    /// <summary>L'image fait-elle partie d'un salon auquel cette équipe a accès ?</summary>
    public bool ImageVisibleTo(string name, string? team)
    {
        lock (_lock) return ChannelsFor(team).Any(ch => Get(ch).Msgs.Any(m => m.Img == name));
    }

    public List<string> MissingImages(string ch)
    {
        lock (_lock) return Get(ch).Msgs.Where(m => m.Img != null && !File.Exists(ImagePath(m.Img))).Select(m => m.Img!).Distinct().ToList();
    }

    internal static string? Sniff(byte[] d)
    {
        if (d.Length > 8 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47) return "png";
        if (d.Length > 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "jpg";
        if (d.Length > 6 && Encoding.ASCII.GetString(d, 0, 6) is "GIF87a" or "GIF89a") return "gif";
        if (d.Length > 12 && Encoding.ASCII.GetString(d, 0, 4) == "RIFF" && Encoding.ASCII.GetString(d, 8, 4) == "WEBP") return "webp";
        return null;
    }

    // ------------------------------------------------------------------ Cache

    public (int Messages, int Images, long ImageBytes) Stats()
    {
        int msgs = 0;
        lock (_lock)
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*.jsonl"))
            {
                var ch = Path.GetFileNameWithoutExtension(f);
                if (IsChannel(ch)) msgs += Get(ch).Msgs.Count;
            }
        }
        int imgs = 0; long bytes = 0;
        foreach (var f in Directory.EnumerateFiles(ImageDir)) { imgs++; bytes += new FileInfo(f).Length; }
        return (msgs, imgs, bytes);
    }

    /// <summary>Efface l'historique et les images de ce PC. Les messages plus anciens ne seront plus redemandés aux autres.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _chans.Clear();
            foreach (var ch in new[] { General }.Concat(Teams.All.Select(t => TeamChannel(t.Id)))) _since[ch] = now;
            foreach (var f in Directory.EnumerateFiles(_dir, "*.jsonl*")) try { File.Delete(f); } catch { }
            foreach (var f in Directory.EnumerateFiles(ImageDir)) try { File.Delete(f); } catch { }
            try { File.WriteAllText(_stateFile, JsonSerializer.Serialize(_since)); } catch { }
        }
    }
}
