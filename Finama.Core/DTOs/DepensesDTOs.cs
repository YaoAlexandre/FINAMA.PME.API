namespace Finama.Core.DTOs;

/// <summary>Ligne du registre des dépenses.</summary>
public record DepenseResumeDto(
    Guid Id, string Numero, string Objet, string? Categorie, string? Beneficiaire,
    decimal MontantEstime, decimal? MontantAutorise, decimal MontantPaye, decimal Solde,
    DateTime? DateBesoin, int Statut, string StatutLibelle, string DemandeurNom, DateTime DateDemande,
    int NbPieces, bool JustificatifManquant, bool EnRetard, bool Recurrente = false);

public record PaiementDepenseDto(Guid Id, DateTime DatePaiement, decimal Montant, int Mode, string ModeLibelle, string? Reference, string? Note, string SaisiParNom,
    string? Caisse = null, string? Ecriture = null);

public record PieceDepenseDto(Guid Id, int Type, string TypeLibelle, string NomFichier, string TypeMime, int Taille, string AjouteParNom, DateTime Date);

public record EvenementDepenseDto(DateTime Date, string Action, string Par, string? Commentaire);

/// <summary>Ce que l'utilisateur connecté peut faire sur ce bon (boutons affichés).</summary>
public record ActionsDepenseDto(bool Modifier, bool Decider, bool Payer, bool Annuler, bool AjouterPiece, bool SupprimerPaiement);

public record DepenseDetailDto(
    DepenseResumeDto Resume, string? Description, Guid DemandeurId,
    string? DecideurNom, DateTime? DateDecision, string? CommentaireDecision,
    List<PaiementDepenseDto> Paiements, List<PieceDepenseDto> Pieces, List<EvenementDepenseDto> Historique,
    ActionsDepenseDto Actions,
    string? AlerteBudget = null, bool Recurrente = false);

public record RegistreDepensesDto(
    List<DepenseResumeDto> Lignes,
    int NbAValider, decimal MontantAValider,
    int NbAPayer, decimal SoldeAPayer,
    decimal PayeCeMois, int NbJustificatifsManquants,
    bool VoitTout, List<string> Categories,
    decimal SeuilValidation, bool PeutRegler,
    List<BudgetCategorieDto>? Budgets = null, bool CaisseDisponible = false, bool LiaisonCompta = false);

/// <summary>Réglages : seuil de validation automatique (0 = tout passe par la direction).</summary>
public record ParametresDepensesDto(decimal SeuilValidation);

public record SaveDepenseRequest(string Objet, string? Categorie, string? Beneficiaire, string? Description, decimal MontantEstime, DateTime? DateBesoin);

/// <summary>Decision : "valider", "refuser", "modifier" (à modifier par le demandeur) ou "reporter".</summary>
public record DecisionDepenseRequest(string Decision, decimal? MontantAutorise, string? Commentaire);

/// <param name="SessionCaisseId">Espèces prises dans une caisse ouverte : elles sont retirées du théorique de sa clôture.</param>
public record PaiementDepenseRequest(DateTime DatePaiement, decimal Montant, int Mode, string? Reference, string? Note, Guid? SessionCaisseId = null);

public record AnnulerDepenseRequest(string? Motif);

// ─────────── Caisse ───────────

/// <summary>Caisse ouverte d'où l'on peut sortir des espèces pour payer une dépense.</summary>
public record CaisseOuverteDto(Guid SessionId, string Caisse, string Magasin, string Caissier, DateTime Ouverture, decimal EspecesDisponibles);

// ─────────── Catégories et budgets ───────────

/// <summary>Budget d'une catégorie pour le mois : engagé = dépenses validées du mois ; en attente = demandes pas encore validées.</summary>
public record BudgetCategorieDto(string Categorie, decimal? BudgetMensuel, string? CompteCharge, string CompteParDefaut,
    decimal Engage, decimal Paye, decimal EnAttente, decimal? Reste, int? Pourcentage, bool Personnalisee = false);

public record BudgetsDepensesDto(int Annee, int Mois, List<BudgetCategorieDto> Categories, bool PeutRegler, bool LiaisonCompta);

/// <param name="Supprimer">Retire une catégorie ajoutée par l'entreprise (les demandes qui l'utilisent la gardent).</param>
public record SaveCategorieDepenseRequest(string Categorie, decimal? BudgetMensuel, string? CompteCharge, bool Supprimer = false);

// ─────────── Dépenses récurrentes ───────────

public record DepenseRecurrenteDto(Guid Id, string Objet, string? Categorie, string? Beneficiaire, string? Description, decimal Montant,
    int Frequence, string FrequenceLibelle, int Jour, DateTime ProchaineEcheance, DateTime ProchaineCreation, int JoursAvance, bool Active,
    string DemandeurNom, DateTime? DerniereCreation, int NbCreees);

public record SaveDepenseRecurrenteRequest(string Objet, string? Categorie, string? Beneficiaire, string? Description, decimal Montant,
    int Frequence, DateTime ProchaineEcheance, int JoursAvance, bool Active);
