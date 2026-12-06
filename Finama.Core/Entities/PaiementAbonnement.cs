namespace Finama.Core.Entities;

/// <summary>
/// Paiement d'un abonnement Finama par une entreprise cliente, saisi par le SuperAdmin.
/// Entité plateforme (pas TenantEntity) : elle n'est lue que par l'espace SuperAdmin.
/// Une annulation (erreur de saisie) passe par IsDeleted ; l'échéance n'est pas modifiée.
/// </summary>
public class PaiementAbonnement : BaseEntity
{
    public Guid TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;

    public decimal Montant { get; set; }
    public string Devise { get; set; } = "XOF";
    public ModePaiementAbonnement Mode { get; set; } = ModePaiementAbonnement.MobileMoney;
    /// <summary>Référence de la transaction (Mobile Money, virement…).</summary>
    public string? Reference { get; set; }
    public string? Note { get; set; }

    public PlanAbonnement Plan { get; set; }
    public int DureeJours { get; set; }
    public DateTime DatePaiement { get; set; } = DateTime.UtcNow;
    /// <summary>Période couverte par ce paiement.</summary>
    public DateTime PeriodeDebut { get; set; }
    public DateTime PeriodeFin { get; set; }

    public Guid? EnregistreParId { get; set; }
    public string? EnregistrePar { get; set; }
}

public enum ModePaiementAbonnement
{
    MobileMoney = 0,
    Especes = 1,
    Virement = 2,
    Carte = 3,
    Autre = 9
}
