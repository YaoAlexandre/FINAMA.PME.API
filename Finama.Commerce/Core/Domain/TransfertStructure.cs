namespace Finama.Commerce.Core.Domain;

public enum StatutTransfertStructure { Envoye = 0, Recu = 1, Annule = 2 }

/// <summary>
/// Marchandises envoyées d'une structure (entreprise) à une autre du même gérant.
/// Volontairement hors du filtre multi-entreprises : la structure qui envoie et celle qui reçoit doivent toutes deux le voir.
/// Chaque écriture de stock reste faite dans sa propre structure : la sortie à l'envoi (structure source ouverte),
/// l'entrée à la réception (structure cible ouverte). L'accès est contrôlé par le service (gérant des deux structures).
/// </summary>
public class TransfertStructure
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Numero { get; set; } = "";
    public Guid SourceTenantId { get; set; }
    public string SourceNom { get; set; } = "";
    public Guid CibleTenantId { get; set; }
    public string CibleNom { get; set; } = "";
    public Guid MagasinSourceId { get; set; }
    public string MagasinSourceNom { get; set; } = "";
    public Guid? MagasinCibleId { get; set; }
    public string? MagasinCibleNom { get; set; }
    public StatutTransfertStructure Statut { get; set; } = StatutTransfertStructure.Envoye;
    public string? Note { get; set; }
    public DateTime DateEnvoi { get; set; }
    public Guid EnvoyeParId { get; set; }
    public string EnvoyeParNom { get; set; } = "";
    public DateTime? DateReception { get; set; }
    public Guid? RecuParId { get; set; }
    public string? RecuParNom { get; set; }
    public DateTime? DateAnnulation { get; set; }
    public List<TransfertStructureLigne> Lignes { get; set; } = [];
}

/// <summary>Une ligne par article (et par lot pour les articles suivis par lots).</summary>
public class TransfertStructureLigne
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TransfertId { get; set; }
    public Guid ProduitSourceId { get; set; }
    public string Libelle { get; set; } = "";
    public string Reference { get; set; } = "";
    public string? CodeBarres { get; set; }
    public decimal Quantite { get; set; }
    public decimal CoutUnitaire { get; set; }            // coût d'achat moyen (ou du lot) au moment de l'envoi
    public Guid? LotSourceId { get; set; }
    public string? NumeroLot { get; set; }
    public DateOnly? DatePeremption { get; set; }
    public Guid? ProduitCibleId { get; set; }            // renseigné à la réception
}
