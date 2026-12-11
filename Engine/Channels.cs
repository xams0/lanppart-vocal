using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace LanppartVocal.Engine;

public sealed record Team(string Id, string Name, string Color);

public static class Teams
{
    public static readonly Team[] All =
    {
        new("rouge", "Rouge", "#e5383b"),
        new("vert", "Vert", "#23a55a"),
        new("bleu", "Bleu", "#3b82f6"),
        new("jaune", "Jaune", "#eab308"),
        new("blanc", "Blanc", "#f2f3f5"),
        new("noir", "Noir", "#16171a"),
        new("rose", "Rose", "#ec4899"),
        // Couleur « arc-en-ciel » : cette valeur sert de repère, l'interface et les bulles dessinent un dégradé.
        new(AdminsId, "Admins", RainbowColor),
    };

    public const string AdminsId = "admins";
    public const string RainbowColor = "#b14dff";

    public static Team? Get(string? id) => id == null ? null : All.FirstOrDefault(t => t.Id == id);
}

/// <summary>
/// Salon vocal répliqué sur tous les PC sans serveur : chaque modification porte une version
/// (horloge hybride) et la plus récente gagne. Une suppression laisse une « pierre tombale »
/// (Deleted) pour qu'un PC qui ne l'a pas encore vue ne fasse pas réapparaître le salon.
/// Noms JSON courts : la liste voyage dans l'annonce UDP envoyée chaque seconde.
/// </summary>
public sealed class VoiceChannel
{
    [JsonPropertyName("i")] public string Id { get; set; } = "";
    [JsonPropertyName("n")] public string Name { get; set; } = "";
    /// <summary>Salon d'équipe (couleur de l'icône).</summary>
    [JsonPropertyName("t"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Team { get; set; }
    /// <summary>Si renseigné : salon réservé aux joueurs de cette équipe.</summary>
    [JsonPropertyName("l"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? LockTeam { get; set; }
    [JsonPropertyName("d"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Deleted { get; set; }
    /// <summary>Ordre d'affichage (fixé à la création, identique sur tous les PC).</summary>
    [JsonPropertyName("o")] public long Order { get; set; }
    [JsonPropertyName("v")] public long V { get; set; }
    [JsonPropertyName("b"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public uint By { get; set; }

    public VoiceChannel Clone() => (VoiceChannel)MemberwiseClone();

    /// <summary>Dernière écriture gagnante, départagée par l'identifiant de l'auteur.</summary>
    public bool NewerThan(VoiceChannel o) => V != o.V ? V > o.V : By > o.By;

    public bool IsValid() =>
        Id.Length is > 0 and <= 40 && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 40 &&
        (Team == null || Teams.Get(Team) != null) && (LockTeam == null || Teams.Get(LockTeam) != null);
}

public static class ChannelBook
{
    public const string GeneralId = "general";
    public const int MaxLive = 40;
    public const int MaxTombstones = 40;

    public static List<VoiceChannel> Defaults()
    {
        var l = new List<VoiceChannel> { new() { Id = GeneralId, Name = "Général", Order = 0 } };
        int o = 1;
        foreach (var t in Teams.All) l.Add(t.Id == Teams.AdminsId ? AdminChannel(o++) : new() { Id = "team-" + t.Id, Name = t.Name, Team = t.Id, Order = o++ });
        return l;
    }

    public const string AdminChannelId = "team-" + Teams.AdminsId;

    /// <summary>Salon Admin : réservé aux Admins et invisible pour les autres équipes.</summary>
    public static VoiceChannel AdminChannel(long order) =>
        new() { Id = AdminChannelId, Name = "Admin", Team = Teams.AdminsId, LockTeam = Teams.AdminsId, Order = order };

    /// <summary>Salon caché : réservé aux Admins (les autres équipes ne le voient pas dans la liste).</summary>
    public static bool IsHiddenFrom(VoiceChannel c, string? team) => c.LockTeam == Teams.AdminsId && team != Teams.AdminsId;

    /// <summary>
    /// Reprend les salons créés en 1.0 / 1.1 (simples noms). Les anciens salons par défaut et les doublons
    /// des salons d'équipe sont abandonnés. L'id dépend du nom : le même salon migré sur deux PC fusionne.
    /// </summary>
    public static IEnumerable<VoiceChannel> FromLegacy(IEnumerable<string> names)
    {
        var dropped = new HashSet<string> { "general", "equipe 1", "equipe 2", "afk" };
        foreach (var t in Teams.All) dropped.Add(Normalize(t.Name));
        foreach (var raw in names.Distinct())
        {
            var name = raw.Trim();
            if (name.Length is 0 or > 40 || dropped.Contains(Normalize(name))) continue;
            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(name)))[..10].ToLowerInvariant();
            yield return new VoiceChannel { Id = "n-" + hash, Name = name, Order = 100, V = 1 };
        }
    }

    private static string Normalize(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }
}
