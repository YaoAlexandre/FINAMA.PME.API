namespace Finama.Core.DTOs;

// ===== Fiche d'identification =====

/// <summary>Systeme : 0 = Normal, 1 = Minimal (SMT).</summary>
public record IdentificationEntrepriseDto(
    string? FormeJuridique, string? Rccm, string? NumeroCnss, string? ActivitePrincipale,
    decimal? CapitalSocial, string? RegimeFiscal, string? CentreImpots, DateTime? DateDebutActivite,
    int? Effectif, string? Dirigeants, string? ExpertComptable, string? CommissaireAuxComptes, int Systeme);

/// <summary>Fiche complète pour l'en-tête de la liasse : identification + coordonnées de l'entreprise.</summary>
public record FicheIdentificationDto(
    string RaisonSociale, string? Sigle, string? Adresse, string? Telephone, string? Email, string? NumeroFiscal,
    string? Pays, string Devise, IdentificationEntrepriseDto Identification, List<string> Manquants);

// ===== Immobilisations =====

/// <summary>Mode : 0 = linéaire, 1 = dégressif. Comptes d'amortissement et de dotation : déduits du compte d'immobilisation s'ils sont vides.</summary>
public record ImmobilisationRequest(
    string? Code, string Libelle, Guid CompteImmobilisationId, Guid? CompteAmortissementId, Guid? CompteDotationId,
    DateTime DateAcquisition, DateTime? DateMiseEnService, decimal ValeurAcquisition, int DureeAnnees, int Mode, string? Notes);

public record ImmobilisationDto(
    Guid Id, string Code, string Libelle,
    string CompteImmobilisation, string CompteAmortissement, string CompteDotation,
    Guid CompteImmobilisationId, Guid CompteAmortissementId, Guid CompteDotationId,
    DateTime DateAcquisition, DateTime DateMiseEnService, decimal ValeurAcquisition, int DureeAnnees, int Mode,
    DateTime? DateCession, decimal? PrixCession, string? Notes,
    decimal DotationAnnee, decimal CumulFinAnnee, decimal ValeurNette, string Etat, bool DotationPassee);

public record LignePlanAmortissementDto(int Annee, decimal BaseAmortissable, decimal Taux, decimal Dotation, decimal Cumul, decimal ValeurNette, bool Passee);

public record ResultatDotationsDto(int NbImmobilisations, decimal Total, string? ReferenceEcriture, string Message);

public record CessionImmobilisationRequest(DateTime DateCession, decimal PrixCession, bool Comptabiliser);

// ===== Lettrage et balance âgée =====

public record CompteLettrableDto(Guid CompteId, string Numero, string Libelle, decimal Solde, int NbNonLettrees);

public record LigneLettrageDto(Guid LigneId, DateTime Date, DateTime? Echeance, string Journal, string Reference, string Libelle,
    string? Tiers, decimal Debit, decimal Credit, string? Lettrage);

public record LettrerRequest(List<Guid> LigneIds);

public record ResultatLettrageDto(int NbLettrages, int NbLignes, string Message);

/// <summary>Montants restant dus, répartis par ancienneté depuis l'échéance (date de la facture à défaut).</summary>
public record LigneBalanceAgeeDto(string Tiers, string Compte, decimal NonEchu, decimal De1a30, decimal De31a60, decimal De61a90,
    decimal Plus90, decimal Total, DateTime? PlusAncienneEcheance);

public record BalanceAgeeDto(string Type, DateTime DateReference, List<LigneBalanceAgeeDto> Lignes, LigneBalanceAgeeDto Total);

// ===== Rapprochement bancaire =====

public record LigneRapprochementDto(Guid LigneId, DateTime Date, string Reference, string Libelle, decimal Debit, decimal Credit, bool Pointee);

public record RapprochementResumeDto(Guid Id, DateTime DateReleve, decimal SoldeReleve, decimal SoldeComptable, bool EstValide, int NbLignes);

/// <summary>
/// SoldeComptable : solde du compte à la date du relevé (débit − crédit).
/// SoldeReleveTheorique = SoldeComptable − encaissements non pointés + décaissements non pointés.
/// </summary>
public record EtatRapprochementDto(
    Guid CompteId, string Compte, DateTime DateReleve, Guid? BrouillonId, decimal? SoldeReleve,
    decimal SoldeComptable, decimal EncaissementsNonPointes, decimal DecaissementsNonPointes, decimal SoldeReleveTheorique,
    decimal? Ecart, List<LigneRapprochementDto> Lignes, List<RapprochementResumeDto> Historique);

public record EnregistrerRapprochementRequest(Guid CompteId, DateTime DateReleve, decimal SoldeReleve, List<Guid> LignesPointees,
    bool Valider, string? Commentaire);

// ===== Déclaration de TVA =====

public record LigneTvaDto(string Compte, string Libelle, decimal Montant);

public record DeclarationTvaDto(
    DateTime Du, DateTime Au,
    decimal ChiffreAffairesHT, decimal TvaCollectee, List<LigneTvaDto> DetailCollectee,
    decimal TvaDeductible, List<LigneTvaDto> DetailDeductible,
    decimal CreditAnterieur, decimal TvaNette, decimal TvaAPayer, decimal CreditAReporter,
    string? LiquidationReference, List<string> Avertissements);
