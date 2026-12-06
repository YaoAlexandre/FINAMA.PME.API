using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace Finama.API.Imports;

/// <summary>
/// Lecture souple d'un fichier Excel fourni par un client : la ligne d'en-têtes est cherchée dans les
/// 10 premières lignes, et chaque colonne est reconnue par plusieurs intitulés possibles
/// (« Nom & Prénom », « Nom », « Client »… ; accents, espaces et ponctuation ignorés).
/// </summary>
public sealed class LecteurExcel
{
    public const int LignesMax = 5000;
    public const long TailleMax = 5 * 1024 * 1024;

    private readonly IXLWorksheet _feuille;
    private readonly int _ligneEntetes;
    private readonly Dictionary<string, int> _colonnes;           // champ → n° de colonne
    public IReadOnlyDictionary<string, string> EntetesTrouves { get; }   // champ → intitulé lu dans le fichier

    private LecteurExcel(IXLWorksheet feuille, int ligneEntetes, Dictionary<string, int> colonnes, Dictionary<string, string> entetes)
    {
        _feuille = feuille;
        _ligneEntetes = ligneEntetes;
        _colonnes = colonnes;
        EntetesTrouves = entetes;
    }

    /// <summary>
    /// Ouvre le classeur et repère les colonnes. champs : champ → intitulés acceptés ; obligatoire : champ sans lequel
    /// la feuille n'est pas reconnue. Lève <see cref="InvalidDataException"/> avec un message clair si le fichier ne convient pas.
    /// </summary>
    public static LecteurExcel Ouvrir(Stream flux, IReadOnlyDictionary<string, string[]> champs, string obligatoire, string libelleObligatoire)
    {
        XLWorkbook classeur;
        try { classeur = new XLWorkbook(flux); }
        catch { throw new InvalidDataException("Fichier illisible : enregistrez-le au format Excel .xlsx (Fichier → Enregistrer sous)."); }

        var synonymes = champs.ToDictionary(c => c.Key, c => c.Value.Select(Normaliser).ToHashSet());

        foreach (var feuille in classeur.Worksheets)
        {
            var derniereColonne = feuille.LastColumnUsed()?.ColumnNumber() ?? 0;
            var derniereLigne = Math.Min(feuille.LastRowUsed()?.RowNumber() ?? 0, 10);
            for (var ligne = 1; ligne <= derniereLigne; ligne++)
            {
                var colonnes = new Dictionary<string, int>();
                var entetes = new Dictionary<string, string>();
                for (var col = 1; col <= derniereColonne; col++)
                {
                    var brut = feuille.Cell(ligne, col).GetString().Trim();
                    var n = Normaliser(brut);
                    if (n.Length == 0) continue;
                    var champ = synonymes.FirstOrDefault(s => !colonnes.ContainsKey(s.Key) && s.Value.Contains(n)).Key;
                    if (champ is null) continue;
                    colonnes[champ] = col;
                    entetes[champ] = brut;
                }
                if (colonnes.ContainsKey(obligatoire))
                    return new LecteurExcel(feuille, ligne, colonnes, entetes);
            }
        }

        throw new InvalidDataException($"Colonne « {libelleObligatoire} » introuvable. Téléchargez le modèle Excel et recopiez-y vos lignes, ou renommez l'en-tête de la colonne.");
    }

    public bool A(string champ) => _colonnes.ContainsKey(champ);

    /// <summary>Lignes de données non vides (n° de ligne Excel + accès aux cellules). Au plus <see cref="LignesMax"/>.</summary>
    public IEnumerable<LigneExcel> Lignes()
    {
        var derniere = _feuille.LastRowUsed()?.RowNumber() ?? _ligneEntetes;
        if (derniere - _ligneEntetes > LignesMax)
            throw new InvalidDataException($"Fichier trop long : {LignesMax} lignes au maximum par import. Coupez-le en plusieurs fichiers.");

        for (var l = _ligneEntetes + 1; l <= derniere; l++)
        {
            var ligne = new LigneExcel(_feuille.Row(l), _colonnes);
            if (!ligne.EstVide) yield return ligne;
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

    internal LigneExcel(IXLRow ligne, Dictionary<string, int> colonnes)
    {
        _ligne = ligne;
        _colonnes = colonnes;
    }

    public int Numero => _ligne.RowNumber();

    public bool EstVide => _colonnes.Values.All(c => _ligne.Cell(c).IsEmpty() || string.IsNullOrWhiteSpace(_ligne.Cell(c).GetString()));

    /// <summary>Texte de la cellule (un nombre est écrit sans décimales inutiles ni séparateur : 0709336832 reste tel quel s'il est en texte).</summary>
    public string? Texte(string champ)
    {
        if (!_colonnes.TryGetValue(champ, out var col)) return null;
        var cellule = _ligne.Cell(col);
        if (cellule.IsEmpty()) return null;
        string t;
        if (cellule.DataType == XLDataType.Number)
            t = cellule.GetDouble().ToString("0.##########", CultureInfo.InvariantCulture).Replace('.', ',');   // décimale en virgule : jamais confondue avec un point de milliers
        else
            t = cellule.GetString();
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
