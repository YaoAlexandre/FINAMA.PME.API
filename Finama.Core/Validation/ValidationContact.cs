using System.Text.RegularExpressions;

namespace Finama.Core.Validation;

/// <summary>
/// Contrôles communs des coordonnées (clients caisse, clients/fournisseurs comptables, entreprise).
/// Lève ArgumentException (→ HTTP 400 avec le message) ; renvoie les valeurs normalisées à enregistrer.
/// </summary>
public static partial class ValidationContact
{
    /// <summary>
    /// Norme UIT E.164 : 15 chiffres au maximum pour un numéro international complet.
    /// Saisie autorisée : 15 chiffres + « + » + 1 espace de confort = 17 caractères.
    /// </summary>
    public const int TelephoneChiffresMax = 15;
    public const int TelephoneChiffresMin = 8;
    public const int TelephoneSaisieMax = 17;
    public const int EmailMax = 254;
    public const int NomMax = 150;
    public const int AdresseMax = 250;
    public const int NifMax = 30;
    public const decimal MontantMax = 1_000_000_000_000m;

    [GeneratedRegex(@"^\+?[0-9 ]+$")]
    private static partial Regex CaracteresTelephone();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$")]
    private static partial Regex FormeEmail();

    [GeneratedRegex(@"^[A-Za-z0-9\-/ ]+$")]
    private static partial Regex CaracteresNif();

    /// <summary>Téléphone : chiffres, « + » en tête, espaces. Renvoie le numéro sans espaces (ex. +22890000001), ou null si vide.</summary>
    public static string? Telephone(string? saisie, string champ = "Téléphone")
    {
        if (string.IsNullOrWhiteSpace(saisie)) return null;
        var t = saisie.Trim();

        if (t.Length > TelephoneSaisieMax)
            throw new ArgumentException($"{champ} : {TelephoneSaisieMax} caractères maximum.");
        if (!CaracteresTelephone().IsMatch(t))
            throw new ArgumentException($"{champ} : seuls les chiffres, les espaces et le « + » initial sont acceptés.");

        var normalise = t.Replace(" ", "");
        var chiffres = normalise.TrimStart('+').Length;
        if (chiffres < TelephoneChiffresMin)
            throw new ArgumentException($"{champ} : {TelephoneChiffresMin} chiffres au minimum.");
        if (chiffres > TelephoneChiffresMax)
            throw new ArgumentException($"{champ} : {TelephoneChiffresMax} chiffres au maximum (norme internationale E.164).");

        return normalise;
    }

    // Indicatif et longueur du numéro national, par pays (code ISO de l'entreprise)
    private static readonly Dictionary<string, (string Indicatif, int Longueur)> NumerosPays = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CI"] = ("225", 10), ["TG"] = ("228", 8), ["BJ"] = ("229", 10), ["SN"] = ("221", 9), ["BF"] = ("226", 8),
        ["ML"] = ("223", 8), ["NE"] = ("227", 8), ["CM"] = ("237", 9), ["GN"] = ("224", 9), ["GA"] = ("241", 9),
        ["CG"] = ("242", 9), ["CD"] = ("243", 9), ["TD"] = ("235", 8), ["CF"] = ("236", 8), ["GH"] = ("233", 9),
        ["NG"] = ("234", 10), ["MA"] = ("212", 9)
    };

    /// <summary>
    /// Forme de comparaison d'un numéro (le numéro enregistré reste celui saisi) : « 0747393879 » et « +2250747393879 »
    /// donnent la même valeur pour une entreprise en Côte d'Ivoire. Sert à repérer les doublons.
    /// Accepte aussi « 00225… », « 225… » (indicatif sans +) et, en Côte d'Ivoire, le 0 initial perdu par Excel.
    /// Un numéro qui ne correspond pas au pays est laissé tel quel.
    /// </summary>
    public static string? AvecIndicatif(string? telephone, string? paysIso)
    {
        if (string.IsNullOrEmpty(telephone) || telephone.StartsWith('+')) return telephone;
        if (telephone.StartsWith("00")) return "+" + telephone[2..];
        if (paysIso is null || !NumerosPays.TryGetValue(paysIso, out var p)) return telephone;

        if (telephone.Length == p.Longueur + p.Indicatif.Length && telephone.StartsWith(p.Indicatif)) return "+" + telephone;
        if (telephone.Length == p.Longueur) return "+" + p.Indicatif + telephone;
        if (paysIso.Equals("CI", StringComparison.OrdinalIgnoreCase) && telephone.Length == p.Longueur - 1)
            return "+" + p.Indicatif + "0" + telephone;   // Excel a supprimé le 0 du début
        return telephone;
    }

    /// <summary>Formes possibles d'un même numéro en base (anciennes saisies sans indicatif) : pour repérer les doublons.</summary>
    public static IReadOnlyList<string> FormesTelephone(string telephone, string? paysIso)
    {
        var formes = new List<string> { telephone };
        telephone = AvecIndicatif(telephone, paysIso)!;
        if (!formes.Contains(telephone)) formes.Add(telephone);
        if (paysIso is not null && NumerosPays.TryGetValue(paysIso, out var p) && telephone.StartsWith("+" + p.Indicatif))
        {
            var national = telephone[(p.Indicatif.Length + 1)..];
            formes.Add(national);
            formes.Add(p.Indicatif + national);
            formes.Add("00" + p.Indicatif + national);
        }
        return formes;
    }

    /// <summary>E-mail : forme nom@domaine.ext, en minuscules, ou null si vide.</summary>
    public static string? Email(string? saisie, string champ = "E-mail")
    {
        if (string.IsNullOrWhiteSpace(saisie)) return null;
        var e = saisie.Trim().ToLowerInvariant();
        if (e.Length > EmailMax || !FormeEmail().IsMatch(e))
            throw new ArgumentException($"{champ} invalide : format attendu nom@domaine.com");
        return e;
    }

    public static string Nom(string? saisie, string champ = "Nom")
    {
        if (string.IsNullOrWhiteSpace(saisie))
            throw new ArgumentException($"{champ} : obligatoire.");
        var n = saisie.Trim();
        if (n.Length < 2) throw new ArgumentException($"{champ} : 2 caractères au minimum.");
        if (n.Length > NomMax) throw new ArgumentException($"{champ} : {NomMax} caractères au maximum.");
        return n;
    }

    public static string? Texte(string? saisie, int max, string champ)
    {
        if (string.IsNullOrWhiteSpace(saisie)) return null;
        var t = saisie.Trim();
        if (t.Length > max) throw new ArgumentException($"{champ} : {max} caractères au maximum.");
        return t;
    }

    public static string? Nif(string? saisie, string champ = "NIF")
    {
        var n = Texte(saisie, NifMax, champ);
        if (n is not null && !CaracteresNif().IsMatch(n))
            throw new ArgumentException($"{champ} : lettres, chiffres, tirets et barres obliques uniquement.");
        return n?.ToUpperInvariant();
    }

    public static decimal MontantPositif(decimal valeur, string champ)
    {
        if (valeur < 0) throw new ArgumentException($"{champ} : ne peut pas être négatif.");
        if (valeur > MontantMax) throw new ArgumentException($"{champ} : montant trop élevé.");
        return Math.Round(valeur, 2);
    }
}
