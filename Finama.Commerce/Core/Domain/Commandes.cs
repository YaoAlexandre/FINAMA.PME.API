using System.ComponentModel.DataAnnotations;
using Finama.Core.Entities;

namespace Finama.Commerce.Core.Domain;

public enum StatutCommande { EnAttente = 0, Vendue = 1, Annulee = 2 }

/// <summary>
/// Commande client prise en caisse (abonnés payants) : les articles sont RÉSERVÉS, sans encaissement.
/// Le stock physique ne bouge pas, mais la quantité réservée n'est plus vendable aux autres clients.
/// À la vente finale, la commande devient un ticket normal (encaissement, reçu, sortie de stock) ;
/// annulée, elle libère simplement sa réservation.
/// </summary>
public class Commande : TenantEntity
{
    [MaxLength(30)]
    public string Numero { get; set; } = "";
    public Guid MagasinId { get; set; }
    public DateTime DateCommande { get; set; }
    public StatutCommande Statut { get; set; } = StatutCommande.EnAttente;
    public Guid CreeParId { get; set; }

    public Guid? ClientId { get; set; }
    [MaxLength(150)]
    public string? ClientNom { get; set; }               // instantané pour l'affichage (le client peut être renommé)
    [MaxLength(200)]
    public string? Note { get; set; }

    // Livraison prévue (reprise à la vente finale)
    public Guid? LivreurId { get; set; }
    [MaxLength(150)]
    public string? LieuLivraison { get; set; }
    public decimal FraisLivraison { get; set; }

    // Date de retrait ou de livraison prévue (null = tout de suite). Une commande pour plus tard ne bloque pas
    // le stock d'aujourd'hui : elle ne réserve qu'à partir de sa date (production à prévoir d'ici là).
    public DateTime? DatePrevue { get; set; }

    public decimal TotalEstime { get; set; }             // au prix du jour de la commande (le prix de la vente finale fait foi)

    public Guid? VenteId { get; set; }
    public DateTime? DateCloture { get; set; }
    public Guid? ClotureParId { get; set; }
    [MaxLength(200)]
    public string? MotifAnnulation { get; set; }

    public List<CommandeLigne> Lignes { get; set; } = [];
}

public class CommandeLigne : TenantEntity
{
    public Guid CommandeId { get; set; }
    public Guid ProduitId { get; set; }
    [MaxLength(200)]
    public string Libelle { get; set; } = "";
    public decimal Quantite { get; set; }
    public decimal PrixUnitaireTTC { get; set; }
}
