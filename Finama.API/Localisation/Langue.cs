using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Finama.API.Localisation;

/// <summary>
/// Langue de la requête (fr par défaut, en) et traduction des textes français vers l'anglais.
/// Le français reste la langue du code : chaque texte français sert de clé (voir <see cref="TextesEn"/>).
/// Un texte sans traduction est renvoyé tel quel, en français.
/// </summary>
public static class Langue
{
    public static readonly CultureInfo Francais = new("fr-FR");
    public static readonly CultureInfo Anglais = new("en-GB");

    /// <summary>Langue de la requête en cours (posée par <see cref="Finama.API.Middleware.LangueMiddleware"/>).</summary>
    public static bool EstAnglais => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
    public static string Code => EstAnglais ? "en" : "fr";

    /// <summary>Culture des nombres et dates imprimés (reçu PDF) : « 1 250 000 » en français, « 1,250,000 » en anglais.</summary>
    public static CultureInfo Culture => EstAnglais ? Anglais : Francais;

    /// <summary>Lit la langue : paramètre « l » (liens publics) puis en-tête Accept-Language.</summary>
    public static string Detecter(HttpRequest requete)
    {
        var l = requete.Query["l"].ToString();
        if (string.IsNullOrEmpty(l)) l = requete.Headers.AcceptLanguage.ToString();
        return l.TrimStart().StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "fr";
    }

    // ─── Traduction ─────────────────────────────────────────────────────────

    private static readonly Dictionary<string, string> Exacts = new(StringComparer.Ordinal);
    private static readonly List<(Regex Motif, string Modele)> Modeles = [];

    static Langue()
    {
        foreach (var ligne in TextesEn.Tsv.Split('\n'))
        {
            var l = ligne.TrimEnd('\r');
            if (l.Length == 0 || l.StartsWith('#')) continue;
            var i = l.IndexOf(" => ", StringComparison.Ordinal);
            if (i <= 0 || i + 4 >= l.Length) continue;
            var fr = l[..i].Replace("\\n", "\n");
            var en = l[(i + 4)..].Replace("\\n", "\n");
            if (Regex.IsMatch(fr, @"\{\d+\}"))
            {
                // « Stock insuffisant pour « {0} » » → ^Stock insuffisant pour « (?<g0>.+?) »$
                var motif = Regex.Replace(Regex.Escape(fr), @"\\\{(\d+)\}", m => $"(?<g{m.Groups[1].Value}>.+?)");
                Modeles.Add((new Regex("^" + motif + "$", RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)), en));
            }
            else Exacts[fr] = en;
        }
    }

    /// <summary>Traduit un texte français si la requête est en anglais (texte exact ou modèle avec {0}, {1}…).</summary>
    public static string T(string? texte) => texte is null ? "" : EstAnglais ? Traduire(texte) : texte;

    /// <summary>Texte à trous : <c>Langue.T("Ticket {0}", numero)</c>, nombres et dates dans la culture de la langue.</summary>
    public static string T(string modele, params object?[] args) => string.Format(Culture, T(modele), args);

    /// <summary>Traduction anglaise d'un texte français, quelle que soit la langue de la requête.</summary>
    public static string Traduire(string texte)
    {
        if (string.IsNullOrWhiteSpace(texte)) return texte;
        if (Exacts.TryGetValue(texte, out var en)) return en;
        foreach (var (motif, modele) in Modeles)
        {
            Match m;
            try { m = motif.Match(texte); } catch (RegexMatchTimeoutException) { continue; }
            if (!m.Success) continue;
            return Regex.Replace(modele, @"\{(\d+)\}", x => m.Groups["g" + x.Groups[1].Value] is { Success: true } g ? Traduire(g.Value) : x.Value);
        }
        return texte;
    }

    /// <summary>
    /// Traduit les champs « message » / « erreur » d'une réponse JSON (à toute profondeur).
    /// Renvoie null si rien n'a changé (ou si le contenu n'est pas du JSON lisible).
    /// </summary>
    public static byte[]? TraduireJson(byte[] json)
    {
        JsonNode? racine;
        try { racine = JsonNode.Parse(json); } catch { return null; }
        if (racine is null) return null;
        var modifie = false;
        Parcourir(racine, ref modifie);
        return modifie ? System.Text.Encoding.UTF8.GetBytes(racine.ToJsonString()) : null;
    }

    private static readonly HashSet<string> Champs = new(StringComparer.OrdinalIgnoreCase) { "message", "erreur", "erreurs", "title" };

    private static void Parcourir(JsonNode noeud, ref bool modifie)
    {
        switch (noeud)
        {
            case JsonObject o:
                foreach (var cle in o.Select(p => p.Key).ToList())
                {
                    var valeur = o[cle];
                    if (valeur is JsonValue v && Champs.Contains(cle) && v.TryGetValue<string>(out var s))
                    {
                        var t = Traduire(s);
                        if (!ReferenceEquals(t, s) && t != s) { o[cle] = t; modifie = true; }
                    }
                    else if (valeur is JsonArray a && Champs.Contains(cle))
                    {
                        for (var i = 0; i < a.Count; i++)
                            if (a[i] is JsonValue av && av.TryGetValue<string>(out var sa)) { var t = Traduire(sa); if (t != sa) { a[i] = t; modifie = true; } }
                            else if (a[i] is { } enfant) Parcourir(enfant, ref modifie);
                    }
                    else if (valeur is not null) Parcourir(valeur, ref modifie);
                }
                break;
            case JsonArray tableau:
                foreach (var e in tableau) if (e is not null) Parcourir(e, ref modifie);
                break;
        }
    }
}
