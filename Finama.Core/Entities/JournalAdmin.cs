namespace Finama.Core.Entities;

/// <summary>Trace d'une action faite par un SuperAdmin (approbation, paiement, suppression, message...).</summary>
public class JournalAdmin : BaseEntity
{
    public DateTime DateAction { get; set; } = DateTime.UtcNow;
    public Guid? ParId { get; set; }
    public string? ParNom { get; set; }

    /// <summary>Libellé court de l'action, ex. « Abonnement activé ».</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>Entreprise concernée, s'il y en a une.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>Ce qui est visé : nom d'entreprise, e-mail d'utilisateur, sujet du message...</summary>
    public string? Cible { get; set; }

    public string? Details { get; set; }
}
