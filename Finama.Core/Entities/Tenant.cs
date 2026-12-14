namespace Finama.Core.Entities;

public class Tenant : BaseEntity
{
    public string Nom { get; set; } = string.Empty;
    public string SlugUnique { get; set; } = string.Empty;
    public string? NumeroFiscal { get; set; }
    public string? Adresse { get; set; }
    public string? Telephone { get; set; }
    public string Email { get; set; } = string.Empty;

    // ─── Localisation ─────────────────────────────────────────────────────────
    public Guid PaysId { get; set; }
    public PaysConfig Pays { get; set; } = null!;
    public string DeviseBase { get; set; } = string.Empty;    // copié depuis Pays à la création
    public decimal TauxTVA { get; set; }                      // copié depuis Pays, modifiable
    public bool AssujettTVA { get; set; } = true;
    public string PlanComptableCode { get; set; } = "OHADA";

    // 🔹 Propriétés requises à ajouter :
    public bool Actif { get; set; } = true;

    public DateTime DateCreation { get; set; } = DateTime.UtcNow;

    // ─── Abonnement ───────────────────────────────────────────────────────────
    public PlanAbonnement Plan { get; set; } = PlanAbonnement.Trial;
    public DateTime? AbonnementExpireAt { get; set; }
    public bool EstActif { get; set; } = true;
    /// <summary>Essai gratuit : fonctions payantes ouvertes jusqu'à cette date (fixée par le SuperAdmin) ; null = verrouillées.</summary>
    public DateTime? EssaiProJusquau { get; set; }
    /// <summary>Jours d'accès laissés après la fin de l'abonnement ou de l'essai, avant le blocage (délai de grâce).</summary>
    public int JoursGrace { get; set; } = AbonnementConstants.JoursGraceDefaut;

    /// <summary>Dernier instant d'accès : fin de l'abonnement + délai de grâce (null : pas d'échéance).</summary>
    public DateTime? FinAcces => AbonnementExpireAt?.AddDays(JoursGrace);
    /// <summary>Vrai tant que la fin de l'abonnement + le délai de grâce n'est pas dépassée.</summary>
    public bool AccesOuvert(DateTime maintenant) => !(FinAcces < maintenant);
    /// <summary>Fonctions réservées ouvertes : formule payante, ou essai avec fonctions payantes ouvertes par le SuperAdmin.</summary>
    public bool FonctionsPayantes(DateTime maintenant) => Plan != PlanAbonnement.Trial || EssaiProJusquau > maintenant;
    // ─── Coordonnées de paiement (imprimées sur les factures et les devis) ────
    public string? BanqueNom { get; set; }
    /// <summary>RIB / numéro de compte (historique : ce champ porte le RIB, pas le code BIC).</summary>
    public string? BanqueBIC { get; set; }
    public string? BanqueRIB { get; set; }               // inutilisé
    public string? BanqueTitulaire { get; set; }
    /// <summary>Code SWIFT / BIC de la banque.</summary>
    public string? BanqueSwift { get; set; }
    /// <summary>Numéros Mobile Money, un par ligne (ex. « Orange Money : 07 00 00 00 00 »).</summary>
    public string? MobileMoney { get; set; }

    // ─── Factures et devis : textes libres (abonnés payants) ──────────────────
    public string? DocumentEntete { get; set; }
    public string? DocumentPied { get; set; }
    /// <summary>Couleur principale des factures et devis (#RRGGBB) ; vide : vert Finama.</summary>
    public string? DocumentCouleur { get; set; }

    // ─── Numérotation des devis (abonnés payants ; sinon DEV-2026-0001) ───────
    /// <summary>Préfixe des devis (ex. « PRO », « MB-DV ») ; vide : « DEV ».</summary>
    public string? DevisPrefixe { get; set; }
    /// <summary>L'année figure dans le numéro et la séquence repart à 1 chaque année.</summary>
    public bool DevisAvecAnnee { get; set; } = true;
    /// <summary>Nombre de chiffres du compteur (3 à 6).</summary>
    public int DevisChiffres { get; set; } = 4;

    /// <summary>Logo (data URL PNG/JPEG/WebP, 300 Ko max) : tickets de caisse, factures, en-tête.</summary>
    public string? LogoDataUrl { get; set; }

    /// <summary>Modules ouverts à l'entreprise (géré par le SuperAdmin selon l'abonnement).</summary>
    public ModuleFinama Modules { get; set; } = ModuleFinama.Tous;
    // ─── Navigation ───────────────────────────────────────────────────────────
    public ICollection<Utilisateur> Utilisateurs { get; set; } = [];
    public ICollection<CompteComptable> CompteComptables { get; set; } = [];
    public ICollection<EcritureComptable> Ecritures { get; set; } = [];
    public ICollection<Facture> Factures { get; set; } = [];
    public ICollection<ExerciceComptable> Exercices { get; set; } = [];
    public ICollection<Tiers> Tiers { get; set; } = [];

    /// <summary>
    /// Initialise DeviseBase et TauxTVA depuis le pays chargé.
    /// À appeler après avoir assigné Pays.
    /// </summary>
    public void AppliquerConfigPays()
    {
        DeviseBase = Pays.DeviseCode;
        TauxTVA = Pays.TauxTVAStandard;
    }

    /// <summary>
    /// Indique si l'entreprise dispose d'un accès valide (non expiré et actif).
    /// </summary>
    public bool HasActiveSubscription => EstActif &&
        (!AbonnementExpireAt.HasValue || AbonnementExpireAt.Value >= DateTime.UtcNow);

    /// <summary>
    /// Active ou renouvelle l'abonnement pour une durée donnée en mois.
    /// </summary>
    public void RenouvelerAbonnement(PlanAbonnement nouveauPlan, int mois)
    {
        Plan = nouveauPlan;
        var dateBase = (AbonnementExpireAt.HasValue && AbonnementExpireAt.Value > DateTime.UtcNow)
            ? AbonnementExpireAt.Value
            : DateTime.UtcNow;

        AbonnementExpireAt = dateBase.AddMonths(mois);
        EstActif = true;
    }
}

public enum PlanAbonnement
{
    Trial = 0,
    Starter = 1,
    Pro = 2,
    Business = 3,
}

public static class AbonnementConstants
{
    public const int DureeEssaiJours = 30;
    /// <summary>Délai de grâce par défaut après l'échéance, avant le blocage.</summary>
    public const int JoursGraceDefaut = 7;
    public const int JoursGraceMax = 90;
}