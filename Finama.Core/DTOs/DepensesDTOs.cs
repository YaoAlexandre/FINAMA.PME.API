namespace Finama.Core.DTOs;

/// <summary>Ligne du registre des dépenses.</summary>
public record DepenseResumeDto(
    Guid Id, string Numero, string Objet, string? Categorie, string? Beneficiaire,
    decimal MontantEstime, decimal? MontantAutorise, decimal MontantPaye, decimal Solde,
    DateTime? DateBesoin, int Statut, string StatutLibelle, string DemandeurNom, DateTime DateDemande,
    int NbPieces, bool JustificatifManquant, bool EnRetard);

public record PaiementDepenseDto(Guid Id, DateTime DatePaiement, decimal Montant, int Mode, string ModeLibelle, string? Reference, string? Note, string SaisiParNom);

public record PieceDepenseDto(Guid Id, int Type, string TypeLibelle, string NomFichier, string TypeMime, int Taille, string AjouteParNom, DateTime Date);

public record EvenementDepenseDto(DateTime Date, string Action, string Par, string? Commentaire);

/// <summary>Ce que l'utilisateur connecté peut faire sur ce bon (boutons affichés).</summary>
public record ActionsDepenseDto(bool Modifier, bool Decider, bool Payer, bool Annuler, bool AjouterPiece, bool SupprimerPaiement);

public record DepenseDetailDto(
    DepenseResumeDto Resume, string? Description, Guid DemandeurId,
    string? DecideurNom, DateTime? DateDecision, string? CommentaireDecision,
    List<PaiementDepenseDto> Paiements, List<PieceDepenseDto> Pieces, List<EvenementDepenseDto> Historique,
    ActionsDepenseDto Actions);

public record RegistreDepensesDto(
    List<DepenseResumeDto> Lignes,
    int NbAValider, decimal MontantAValider,
    int NbAPayer, decimal SoldeAPayer,
    decimal PayeCeMois, int NbJustificatifsManquants,
    bool VoitTout, List<string> Categories);

public record SaveDepenseRequest(string Objet, string? Categorie, string? Beneficiaire, string? Description, decimal MontantEstime, DateTime? DateBesoin);

/// <summary>Decision : "valider", "refuser", "modifier" (à modifier par le demandeur) ou "reporter".</summary>
public record DecisionDepenseRequest(string Decision, decimal? MontantAutorise, string? Commentaire);

public record PaiementDepenseRequest(DateTime DatePaiement, decimal Montant, int Mode, string? Reference, string? Note);

public record AnnulerDepenseRequest(string? Motif);
