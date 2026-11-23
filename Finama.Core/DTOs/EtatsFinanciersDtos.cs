namespace Finama.Core.DTOs;

// ===== États financiers SYSCOHADA (bilan, compte de résultat, flux de trésorerie, contrôles) =====

public record ExerciceResumeDto(Guid Id, int Annee, DateTime DateDebut, DateTime DateFin, bool EstCloture);

public record LigneActifDto(string Ref, string Libelle, decimal Brut, decimal AmortDeprec, decimal Net, decimal? NetN1);

public record SectionActifDto(string Titre, List<LigneActifDto> Lignes,
    decimal TotalBrut, decimal TotalAmortDeprec, decimal TotalNet, decimal? TotalNetN1);

public record LignePassifDto(string Ref, string Libelle, decimal Montant, decimal? MontantN1);

public record SectionPassifDto(string Titre, List<LignePassifDto> Lignes, decimal Total, decimal? TotalN1);

/// <summary>Ligne du compte de résultat ou du tableau des flux. Type : « ligne », « solde » ou « titre ».</summary>
public record LigneEtatDto(string Ref, string Libelle, decimal? Montant, decimal? MontantN1, string Type);

/// <summary>Niveau : « ok », « info », « attention » ou « erreur ».</summary>
public record ControleEtatDto(string Niveau, string Libelle, string? Detail);

public record EtatsFinanciersDto(
    ExerciceResumeDto Exercice,
    string? LibelleN1,      // libellé de la colonne de comparaison (« 2025 », « Ouverture 2026 »), null s'il n'y en a pas
    List<SectionActifDto> Actif, decimal TotalActif, decimal? TotalActifN1,
    List<SectionPassifDto> Passif, decimal TotalPassif, decimal? TotalPassifN1,
    List<LigneEtatDto> CompteResultat,
    List<LigneEtatDto> FluxTresorerie,
    List<ControleEtatDto> Controles);
