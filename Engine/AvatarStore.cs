using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace LanppartVocal.Engine;

/// <summary>
/// Photos de profil : petites images carrées (recadrées dans l'appli, 256 px, JPEG), nommées par leur empreinte
/// SHA-256. La sienne est annoncée dans la balise UDP (nom seulement) ; les autres PC la demandent une fois en TCP
/// à son propriétaire, vérifient l'empreinte et la gardent en cache. Rien n'est chargé pendant les parties.
/// </summary>
public sealed partial class AvatarStore
{
    public const int MaxBytes = 256 * 1024;
    public string Dir { get; }
    private readonly HashSet<string> _have = new();

    [GeneratedRegex("^[0-9a-f]{64}\\.(jpg|png)$")]
    private static partial Regex NameRx();

    public AvatarStore(string dir)
    {
        Dir = dir;
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            var n = Path.GetFileName(f);
            if (IsValidName(n)) _have.Add(n);
        }
    }

    public static bool IsValidName(string? name) => name != null && NameRx().IsMatch(name);

    /// <summary>Avatars par défaut (d01 à d10) : livrés avec l'appli dans wwwroot\img\avatars, jamais transférés.</summary>
    public static bool IsDefault(string? name) => name is { Length: 3 } && name[0] == 'd' && int.TryParse(name.AsSpan(1), out var n) && n is >= 1 and <= DefaultCount;
    public const int DefaultCount = 10;

    public static string DefaultPath(string name) => Path.Combine(AppContext.BaseDirectory, "wwwroot", "img", "avatars", name + ".jpg");

    /// <summary>Fichier image de cet avatar s'il est disponible sur ce PC, sinon null.</summary>
    public string? FileOf(string? name) => IsDefault(name) ? DefaultPath(name!) : Has(name) ? PathOf(name!) : null;

    /// <summary>Nom à afficher dans l'interface (null si l'image n'est pas encore arrivée).</summary>
    public string? Shown(string? name) => IsDefault(name) || Has(name) ? name : null;

    public bool Has(string? name)
    {
        if (!IsValidName(name)) return false;
        lock (_have) return _have.Contains(name!);
    }

    public string PathOf(string name) => Path.Combine(Dir, name);

    /// <summary>Enregistre sa propre photo ; renvoie son nom. Lève une exception si l'image n'est pas acceptable.</summary>
    public string Save(byte[] data)
    {
        if (data.Length == 0 || data.Length > MaxBytes) throw new InvalidDataException("Photo trop lourde (256 Ko maximum).");
        var ext = ChatStore.Sniff(data);
        if (ext is not ("jpg" or "png")) throw new InvalidDataException("Format de photo non pris en charge.");
        var name = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant() + "." + ext;
        Write(name, data);
        return name;
    }

    /// <summary>Photo reçue d'un autre PC : acceptée seulement si l'empreinte et le format correspondent au nom.</summary>
    public bool StoreReceived(string name, byte[] data)
    {
        if (!IsValidName(name) || data.Length == 0 || data.Length > MaxBytes) return false;
        if (Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant() != name[..64] || ChatStore.Sniff(data) != name[65..]) return false;
        try { Write(name, data); return true; }
        catch { return false; }
    }

    private void Write(string name, byte[] data)
    {
        var path = PathOf(name);
        if (!File.Exists(path))
        {
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, true);
        }
        lock (_have) _have.Add(name);
    }
}
