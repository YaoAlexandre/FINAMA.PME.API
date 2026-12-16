namespace Finama.Core.Entities;

/// <summary>
/// Circuit d'une demande de dépense : À valider → (À modifier | Reportée | Refusée) ou À payer → Partiellement payée → Payée.
/// Annulée : abandon avant tout paiement. Les demandes refusées, reportées ou annulées restent visibles dans le registre.
/// </summary>
public enum StatutDepense
{
    AValider = 0,
    AModifier = 1,
    APayer = 2,
    PartiellementPayee = 3,
    Payee = 4,
    Refusee = 5,
    Reportee = 6,
    Annulee = 7
}

public enum ModePaiementDepense { Especes = 0, Banque = 1, MobileMoney = 2, Cheque = 3, Autre = 4 }

public enum TypePieceDepense { Devis = 0, Facture = 1, Recu = 2, PreuvePaiement = 3, BonLivraison = 4, Autre = 5 }

/// <summary>Bon de dépense numéroté (BD-2026-001) : relie la demande, l'accord, les paiements et les justificatifs.</summary>
public class Depense : TenantEntity
{
    public string Numero { get; set; } = string.Empty;
    public string Objet { get; set; } = string.Empty;
    public string? Categorie { get; set; }
    public string? Beneficiaire { get; set; }              // fournisseur ou bénéficiaire
    public string? Description { get; set; }
    public decimal MontantEstime { get; set; }
    public decimal? MontantAutorise { get; set; }          // fixé par la direction à la validation
    public decimal MontantPaye { get; set; }               // somme des paiements
    public DateTime? DateBesoin { get; set; }              // date à laquelle l'achat est nécessaire (échéance)
    public Guid? RecurrenteId { get; set; }                // créée automatiquement par une dépense récurrente
    public StatutDepense Statut { get; set; } = StatutDepense.AValider;

    public Guid DemandeurId { get; set; }
    public string DemandeurNom { get; set; } = string.Empty;
    public DateTime DateDemande { get; set; } = DateTime.UtcNow;

    public Guid? DecideurId { get; set; }
    public string? DecideurNom { get; set; }
    public DateTime? DateDecision { get; set; }
    public string? CommentaireDecision { get; set; }

    public List<PaiementDepense> Paiements { get; set; } = [];
    public List<PieceDepense> Pieces { get; set; } = [];
    public List<EvenementDepense> Evenements { get; set; } = [];
}

/// <summary>Un règlement (acompte ou solde) d'une dépense validée.</summary>
public class PaiementDepense : TenantEntity
{
    public Guid DepenseId { get; set; }
    public Depense? Depense { get; set; }
    public DateTime DatePaiement { get; set; }
    public decimal Montant { get; set; }
    public ModePaiementDepense Mode { get; set; }
    public string? Reference { get; set; }                 // n° de transaction Mobile Money, virement, chèque…
    public string? Note { get; set; }
    public Guid SaisiParId { get; set; }
    public string SaisiParNom { get; set; } = string.Empty;
    public Guid? SessionCaisseId { get; set; }             // espèces sorties d'une caisse ouverte (module Commerce)
    public string? CaisseLibelle { get; set; }
    public string? EcritureReference { get; set; }         // écriture comptable passée automatiquement (CA-2026-000012)
}

/// <summary>Justificatif rattaché au bon : devis, facture, reçu, preuve de paiement…</summary>
public class PieceDepense : TenantEntity
{
    public Guid DepenseId { get; set; }
    public Depense? Depense { get; set; }
    public TypePieceDepense Type { get; set; }
    public string NomFichier { get; set; } = string.Empty;
    public string TypeMime { get; set; } = string.Empty;
    public int Taille { get; set; }
    public byte[] Contenu { get; set; } = [];
    public string AjouteParNom { get; set; } = string.Empty;
}

/// <summary>Réglages des dépenses de l'entreprise (une ligne par entreprise).</summary>
public class ParametresDepenses : TenantEntity
{
    /// <summary>Jusqu'à ce montant, une demande est validée automatiquement (0 = la direction valide tout).</summary>
    public decimal SeuilValidation { get; set; }
}

/// <summary>Historique du bon : qui a fait quoi et quand (demande, décision, paiement, pièce…).</summary>
public class EvenementDepense : TenantEntity
{
    public Guid DepenseId { get; set; }
    public Depense? Depense { get; set; }
    public DateTime Date { get; set; } = DateTime.UtcNow;
    public string Action { get; set; } = string.Empty;
    public string Par { get; set; } = string.Empty;
    public string? Commentaire { get; set; }
}

/// <summary>Catégorie de dépense de l'entreprise : budget mensuel (plafond) et compte de charge pour la compta.</summary>
public class CategorieDepense : TenantEntity
{
    public string Nom { get; set; } = string.Empty;
    public decimal? BudgetMensuel { get; set; }            // null = pas de plafond
    public string? CompteCharge { get; set; }              // ex. 622200 ; vide = compte par défaut de la catégorie
}

public enum FrequenceDepense { Mensuelle = 0, Trimestrielle = 1, Annuelle = 2, Hebdomadaire = 3 }

/// <summary>
/// Dépense qui revient (loyer, électricité, salaires…) : la demande est créée automatiquement
/// quelques jours avant chaque échéance, puis suit le circuit normal (seuil, direction, paiement).
/// </summary>
public class DepenseRecurrente : TenantEntity
{
    public string Objet { get; set; } = string.Empty;
    public string? Categorie { get; set; }
    public string? Beneficiaire { get; set; }
    public string? Description { get; set; }
    public decimal Montant { get; set; }
    public FrequenceDepense Frequence { get; set; }
    public int Jour { get; set; } = 1;                     // jour du mois de l'échéance (1 à 31 ; ramené au dernier jour si besoin)
    public DateTime ProchaineEcheance { get; set; }
    public int JoursAvance { get; set; } = 5;              // la demande est créée ce nombre de jours avant l'échéance
    public bool Active { get; set; } = true;
    public Guid DemandeurId { get; set; }
    public string DemandeurNom { get; set; } = string.Empty;
    public DateTime? DerniereCreation { get; set; }
    public int NbCreees { get; set; }
}
