namespace Finama.Core.Entities;

// ─── Fiche d'identification (en-tête de la liasse fiscale SYSCOHADA) ─────────────

/// <summary>Renseignements légaux de l'entreprise repris en tête des états financiers. Une seule fiche par entreprise.</summary>
public class IdentificationEntreprise : TenantEntity
{
    public string? FormeJuridique { get; set; }          // SARL, SA, SAS, EI, SNC, GIE...
    public string? Rccm { get; set; }                    // registre du commerce
    public string? NumeroCnss { get; set; }
    public string? ActivitePrincipale { get; set; }
    public decimal? CapitalSocial { get; set; }
    public string? RegimeFiscal { get; set; }            // Réel normal, Réel simplifié, Synthétique...
    public string? CentreImpots { get; set; }
    public DateTime? DateDebutActivite { get; set; }
    public int? Effectif { get; set; }
    /// <summary>Un dirigeant par ligne : « Nom — Qualité ».</summary>
    public string? Dirigeants { get; set; }
    public string? ExpertComptable { get; set; }
    public string? CommissaireAuxComptes { get; set; }
    /// <summary>Système comptable : Normal, ou SMT (système minimal de trésorerie, très petites entreprises).</summary>
    public SystemeComptable Systeme { get; set; } = SystemeComptable.Normal;
}

public enum SystemeComptable { Normal = 0, Minimal = 1 }

// ─── Immobilisations et amortissements ──────────────────────────────────────────

public enum ModeAmortissement { Lineaire = 0, Degressif = 1 }

public class Immobilisation : TenantEntity
{
    public string Code { get; set; } = string.Empty;
    public string Libelle { get; set; } = string.Empty;
    public Guid CompteImmobilisationId { get; set; }     // 21 à 24
    public Guid CompteAmortissementId { get; set; }      // 28
    public Guid CompteDotationId { get; set; }           // 681
    public DateTime DateAcquisition { get; set; }
    public DateTime DateMiseEnService { get; set; }
    public decimal ValeurAcquisition { get; set; }
    public int DureeAnnees { get; set; }
    public ModeAmortissement Mode { get; set; } = ModeAmortissement.Lineaire;
    public DateTime? DateCession { get; set; }
    public decimal? PrixCession { get; set; }
    public string? Notes { get; set; }
    public ICollection<DotationImmobilisation> Dotations { get; set; } = [];
}

/// <summary>Dotation d'un exercice déjà passée en comptabilité (empêche de la passer deux fois).</summary>
public class DotationImmobilisation : TenantEntity
{
    public Guid ImmobilisationId { get; set; }
    public Immobilisation Immobilisation { get; set; } = null!;
    public Guid ExerciceId { get; set; }
    public decimal Montant { get; set; }
    public Guid EcritureId { get; set; }
}

// ─── Rapprochement bancaire ─────────────────────────────────────────────────────

/// <summary>Relevé bancaire rapproché : les lignes pointées portent son identifiant.</summary>
public class RapprochementBancaire : TenantEntity
{
    public Guid CompteId { get; set; }                   // 52, 55, 57...
    public DateTime DateReleve { get; set; }
    public decimal SoldeReleve { get; set; }             // solde du relevé (positif = en faveur de l'entreprise)
    public decimal SoldeComptable { get; set; }          // solde du compte à la date du relevé
    public bool EstValide { get; set; }
    public DateTime? DateValidation { get; set; }
    public string? Commentaire { get; set; }
}
