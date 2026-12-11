using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace Finama.API.Imports;

/// <summary>
/// Lecture souple d'un fichier Excel fourni par un client : chaque feuille du classeur est lue (une feuille par jour,
/// par mois…), la ligne d'en-têtes est cherchée dans les 20 premières lignes de chaque feuille, et chaque colonne est
/// reconnue par plusieurs intitulés possibles (« Nom & Prénom », « Nom et prénoms », « Client »… ; accents, espaces et
/// ponctuation ignorés). Les colonnes peuvent être placées différemment d'une feuille à l'autre.
/// </summary>
public sealed class LecteurExcel
{
    public const int LignesMax = 5000;
    public const long TailleMax = 5 * 1024 * 1024;

    /// <summary>
    /// Numéro de ligne renvoyé à l'écran : n° de ligne Excel sur la 1re feuille lue, puis
    /// (rang de la feuille × <see cref="PasFeuille"/>) + n° de ligne sur les suivantes (unique dans tout le classeur).
    /// </summary>
    public const int PasFeuille = 100_000;

    private sealed record FeuilleLue(IXLWorksheet Feuille, int Rang, int LigneEntetes, Dictionary<string, int> Colonnes);

    private readonly List<FeuilleLue> _feuilles;
    public IReadOnlyDictionary<string, string> EntetesTrouves { get; }   // champ → intitulé lu dans le fichier

    /// <summary>Noms des feuilles lues, dans l'ordre (rang 0, 1, 2…).</summary>
    public IReadOnlyList<string> FeuillesLues => _feuilles.Select(f => f.Feuille.Name).ToList();

    /// <summary>Feuilles qui contiennent des données mais sans en-tête reconnu (signalées à l'utilisateur).</summary>
    public IReadOnlyList<string> FeuillesIgnorees { get; }

    private LecteurExcel(List<FeuilleLue> feuilles, Dictionary<string, string> entetes, List<string> ignorees)
    {
        _feuilles = feuilles;
        EntetesTrouves = entetes;
        FeuillesIgnorees = ignorees;
    }

    /// <summary>
    /// Ouvre le classeur et repère les colonnes de chaque feuille. champs : champ → intitulés acceptés ; obligatoire : champ sans
    /// lequel une feuille n'est pas lue. Lève <see cref="InvalidDataException"/> avec un message clair si aucune feuille ne convient.
    /// </summary>
    public static LecteurExcel Ouvrir(Stream flux, IReadOnlyDictionary<string, string[]> champs, string obligatoire, string libelleObligatoire)
    {
        XLWorkbook classeur;
        try { classeur = new XLWorkbook(flux); }
        catch { throw new InvalidDataException("Fichier illisible : enregistrez-le au format Excel .xlsx (Fichier → Enregistrer sous)."); }

        var synonymes = champs.ToDictionary(c => c.Key, c => c.Value.Select(Normaliser).ToHashSet());
        var feuilles = new List<FeuilleLue>();
        var entetesTrouves = new Dictionary<string, string>();
        var ignorees = new List<string>();

        foreach (var feuille in classeur.Worksheets.Where(f => f.Visibility == XLWorksheetVisibility.Visible))
        {
            if (feuille.LastRowUsed() is null) continue;   // feuille vide
            var derniereColonne = feuille.LastColumnUsed()?.ColumnNumber() ?? 0;
            var derniereLigne = Math.Min(feuille.LastRowUsed()?.RowNumber() ?? 0, 20);
            FeuilleLue? lue = null;
            for (var ligne = 1; ligne <= derniereLigne && lue is null; ligne++)
            {
                var colonnes = new Dictionary<string, int>();
                var entetes = new Dictionary<string, string>();
                for (var col = 1; col <= derniereColonne; col++)
                {
                    var brut = Texte(feuille.Cell(ligne, col));
                    var n = Normaliser(brut);
                    if (n.Length == 0) continue;
                    var champ = synonymes.FirstOrDefault(s => !colonnes.ContainsKey(s.Key) && s.Value.Contains(n)).Key;
                    // Même intitulé une 2e fois (deux colonnes « Téléphone ») : va dans le champ « …2 » s'il existe
                    if (champ is null)
                    {
                        var dejaPris = synonymes.FirstOrDefault(s => colonnes.ContainsKey(s.Key) && s.Value.Contains(n)).Key;
                        if (dejaPris is not null && synonymes.ContainsKey(dejaPris + "2") && !colonnes.ContainsKey(dejaPris + "2"))
                            champ = dejaPris + "2";
                    }
                    if (champ is null) continue;
                    colonnes[champ] = col;
                    entetes[champ] = brut;
                }
                if (colonnes.ContainsKey(obligatoire))
                {
                    lue = new FeuilleLue(feuille, feuilles.Count, ligne, colonnes);
                    foreach (var (k, v) in entetes) entetesTrouves.TryAdd(k, v);
                }
            }
            if (lue is not null) feuilles.Add(lue);
            else ignorees.Add(feuille.Name);
        }

        if (feuilles.Count == 0)
            throw new InvalidDataException($"Colonne « {libelleObligatoire} » introuvable. Téléchargez le modèle Excel et recopiez-y vos lignes, ou renommez l'en-tête de la colonne.");
        return new LecteurExcel(feuilles, entetesTrouves, ignorees);
    }

    /// <summary>Le champ a été trouvé sur au moins une feuille.</summary>
    public bool A(string champ) => _feuilles.Any(f => f.Colonnes.ContainsKey(champ));

    /// <summary>
    /// Avertissement à afficher : feuilles lues quand il y en a plusieurs, feuilles ignorées faute d'en-tête reconnu.
    /// null si une seule feuille et rien d'ignoré.
    /// </summary>
    public string? Avertissement(string libelleObligatoire)
    {
        var parties = new List<string>();
        if (_feuilles.Count > 1)
            parties.Add($"{_feuilles.Count} feuilles lues : {string.Join(", ", _feuilles.Select(f => $"« {f.Feuille.Name} »"))}.");
        if (FeuillesIgnorees.Count > 0)
            parties.Add($"Feuille(s) non lue(s), sans colonne « {libelleObligatoire} » reconnue : {string.Join(", ", FeuillesIgnorees.Select(f => $"« {f} »"))}.");
        return parties.Count == 0 ? null : string.Join(" ", parties);
    }

    /// <summary>
    /// Lignes de données non vides de toutes les feuilles lues. Au plus <see cref="LignesMax"/> en tout.
    /// remplirFusions : une cellule fusionnée sur plusieurs lignes (nom du client sur 3 lignes, une par produit) donne
    /// sa valeur à chaque ligne, et pas seulement à la première (Excel range le contenu dans la cellule du haut).
    /// </summary>
    public IEnumerable<LigneExcel> Lignes(bool remplirFusions = false)
    {
        var total = _feuilles.Sum(f => (f.Feuille.LastRowUsed()?.RowNumber() ?? f.LigneEntetes) - f.LigneEntetes);
        if (total > LignesMax)
            throw new InvalidDataException($"Fichier trop long : {LignesMax} lignes au maximum par import. Coupez-le en plusieurs fichiers.");

        foreach (var f in _feuilles)
        {
            var derniere = f.Feuille.LastRowUsed()?.RowNumber() ?? f.LigneEntetes;
            for (var l = f.LigneEntetes + 1; l <= derniere; l++)
            {
                var ligne = new LigneExcel(f.Feuille.Row(l), f.Colonnes, f.Rang * PasFeuille + l, remplirFusions);
                if (!ligne.EstVide) yield return ligne;
            }
        }
    }

    /// <summary>Texte d'une cellule sans jamais lever d'exception (formule en erreur « #N/A », valeur non calculée…).</summary>
    internal static string Texte(IXLCell cellule)
    {
        try
        {
            if (cellule.IsEmpty()) return "";
            var v = cellule.CachedValue;
            if (v.IsError) return "";
            return v.ToString(CultureInfo.CurrentCulture).Trim();
        }
        catch
        {
            try { return cellule.GetString().Trim(); } catch { return ""; }
        }
    }

    /// <summary>
    /// Nombre saisi en texte : « 15000 », « 15 000 F », « 2,5 », « 2.5 », « 15.000 » (points de milliers).
    /// null si vide ; FormatException avec un message clair si illisible.
    /// </summary>
    public static decimal? LireNombre(string? texte, string libelle)
    {
        if (string.IsNullOrWhiteSpace(texte)) return null;
        var brut = texte.Trim();
        var t = new string(brut.Where(c => char.IsDigit(c) || c is ',' or '.' or '-').ToArray());
        if (t.Length == 0 || t == "-") throw new FormatException($"{libelle} illisible : « {brut} ».");

        // « 15.000 » ou « 1.250.000 » : points de milliers (groupes de 3 chiffres, pas de virgule)
        var groupes = t.Split('.');
        if (!t.Contains(',') && groupes.Length > 1 && groupes.Skip(1).All(g => g.Length == 3) && groupes[0].TrimStart('-').Length is >= 1 and <= 3)
            t = t.Replace(".", "");
        t = t.Replace(',', '.');

        if (decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return v;
        throw new FormatException($"{libelle} illisible : « {brut} ».");
    }

    /// <summary>Minuscules, sans accents, lettres et chiffres seulement : « Nom & Prénom » → « nomprenom ».</summary>
    public static string Normaliser(string texte)
    {
        var decompose = texte.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decompose.Length);
        foreach (var c in decompose)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}

public sealed class LigneExcel
{
    private readonly IXLRow _ligne;
    private readonly Dictionary<string, int> _colonnes;
    private readonly bool _remplirFusions;

    internal LigneExcel(IXLRow ligne, Dictionary<string, int> colonnes, int numero, bool remplirFusions = false)
    {
        _ligne = ligne;
        _colonnes = colonnes;
        _remplirFusions = remplirFusions;
        Numero = numero;
    }

    /// <summary>N° de ligne Excel (1re feuille lue) ou rang de la feuille × PasFeuille + n° de ligne (feuilles suivantes).</summary>
    public int Numero { get; }

    public bool EstVide => _colonnes.Values.All(c => TexteCellule(Cellule(c)) is null);

    /// <summary>Texte de la cellule (un nombre est écrit sans décimales inutiles ni séparateur : 0709336832 reste tel quel s'il est en texte).</summary>
    public string? Texte(string champ)
        => _colonnes.TryGetValue(champ, out var col) ? TexteCellule(Cellule(col)) : null;

    /// <summary>Cellule de la colonne ; fusionnée et vide : la cellule du haut de la fusion, qui porte la valeur.</summary>
    private IXLCell Cellule(int col)
    {
        var cellule = _ligne.Cell(col);
        if (!_remplirFusions || !cellule.IsEmpty() || !cellule.IsMerged()) return cellule;
        try { return cellule.MergedRange()?.FirstCell() ?? cellule; } catch { return cellule; }
    }

    /// <summary>Valeur calculée comprise pour une formule ; une formule en erreur (« #N/A »…) compte comme vide.</summary>
    private static string? TexteCellule(IXLCell cellule)
    {
        string t;
        try
        {
            if (cellule.IsEmpty()) return null;
            var v = cellule.CachedValue;
            if (v.IsError || v.IsBlank) return null;
            t = v.IsNumber
                ? v.GetNumber().ToString("0.##########", CultureInfo.InvariantCulture).Replace('.', ',')   // décimale en virgule : jamais confondue avec un point de milliers
                : v.ToString(CultureInfo.CurrentCulture);
        }
        catch
        {
            try { t = cellule.GetString(); } catch { return null; }
        }
        t = t.Replace(' ', ' ').Trim();
        return t.Length == 0 ? null : t;
    }

    /// <summary>Nombre : accepte « 15 000 », « 15 000 F », « 2,5 ». null si vide ; lève FormatException si illisible.</summary>
    public decimal? Nombre(string champ, string libelle)
    {
        if (!_colonnes.TryGetValue(champ, out var col)) return null;
        var cellule = _ligne.Cell(col);
        if (cellule.IsEmpty()) return null;
        if (cellule.DataType == XLDataType.Number) return (decimal)cellule.GetDouble();

        var brut = cellule.GetString().Trim();
        if (brut.Length == 0) return null;
        var t = new string(brut.Where(c => char.IsDigit(c) || c is ',' or '.' or '-').ToArray()).Replace(',', '.');
        if (decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return v;
        throw new FormatException($"{libelle} illisible : « {brut} ».");
    }
}
