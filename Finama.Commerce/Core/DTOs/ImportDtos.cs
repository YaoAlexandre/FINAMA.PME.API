namespace Finama.Commerce.Core.DTOs;

// ── Import depuis Excel (clients, articles et stock) ──
// 1. Le fichier est lu : chaque ligne revient avec ses valeurs, modifiables à l'écran (rien n'est enregistré).
// 2. Les lignes vérifiées (corrigées, certaines exclues) sont renvoyées en JSON : nouvelle vérification ou enregistrement.

/// <summary>
/// Statut d'une ligne. Vérification : « ok » (sera créée), « existant » (déjà dans Finama : quantité ajoutée ou ligne ignorée),
/// « doublon » (déjà présent, ignoré), « erreur ». Après enregistrement : « cree », « ajoute », « ignore », « erreur ».
/// Valeurs : contenu de la ligne, champ → texte (clés de <see cref="ResultatImportDto.Champs"/>).
/// </summary>
public record LigneImportDto(int Ligne, string Statut, string Libelle, string? Details, string? Message,
    Dictionary<string, string?>? Valeurs = null);

/// <summary>Colonne modifiable de l'aperçu.</summary>
public record ChampImportDto(string Cle, string Libelle, bool Obligatoire = false, bool Nombre = false);

public record ResultatImportDto(
    bool Confirme,
    int NbLignes, int NbACreer, int NbExistants, int NbErreurs, int NbEnregistrees,
    List<string> ColonnesReconnues, List<LigneImportDto> Lignes, string? Avertissement = null,
    List<ChampImportDto>? Champs = null, string? NomFichier = null,
    List<string>? Feuilles = null);   // feuilles lues (classeur à plusieurs feuilles) : Ligne = rang × 100 000 + n° de ligne

/// <summary>Ligne vérifiée à l'écran, renvoyée pour une nouvelle vérification ou l'enregistrement.</summary>
public record LigneSaisieImport(int Ligne, Dictionary<string, string?> Valeurs);

/// <summary>NbExclues : lignes décochées à l'écran (notées dans l'historique).</summary>
public record ImportLignesRequest(string? NomFichier, List<LigneSaisieImport> Lignes, int NbExclues = 0);

/// <summary>Ligne client (textes bruts, validés par le service).</summary>
public record LigneClientImport(int Ligne, string? Nom, string? Telephone, string? Canal, string? Adresse, string? Commentaire, string? Email, string? Telephone2 = null);

public record ImportHistoriqueDto(DateTime DateImport, string? Par, string? NomFichier,
    int NbLignes, int NbEnregistrees, int NbIgnorees, int NbErreurs, string? Details);
