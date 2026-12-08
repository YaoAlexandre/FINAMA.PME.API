using Finama.Commerce.Core.Domain;

namespace Finama.Commerce.Core.DTOs;

public record CommandeLigneRequest(Guid ProduitId, decimal Quantite);

public record CreerCommandeRequest(Guid MagasinId, Guid? ClientId, IReadOnlyList<CommandeLigneRequest> Lignes,
                                   string? Note = null, Guid? LivreurId = null, string? LieuLivraison = null, decimal FraisLivraison = 0,
                                   DateTime? DatePrevue = null);

public record AnnulerCommandeRequest(string? Motif);

/// <summary>Nouvelle date « pour le » d'une commande en attente (null = tout de suite).</summary>
public record ChangerDateCommandeRequest(DateTime? DatePrevue);

public record CommandeLigneDto(Guid ProduitId, string Libelle, decimal Quantite, decimal PrixUnitaireTTC);

public record CommandeDto(Guid Id, string Numero, Guid MagasinId, DateTime DateCommande, StatutCommande Statut,
                          Guid? ClientId, string? ClientNom, string? ClientTelephone, string? Note,
                          Guid? LivreurId, string? LivreurNom, string? LieuLivraison, decimal FraisLivraison,
                          decimal TotalEstime, Guid? VenteId, string? NumeroTicket, DateTime? DateCloture, string? MotifAnnulation,
                          IReadOnlyList<CommandeLigneDto> Lignes, DateTime? DatePrevue = null);

/// <summary>
/// Besoin d'un article pour les commandes en attente d'un point de vente :
/// commandé pour aujourd'hui (ou en retard) / pour plus tard, stock actuel, et ce qu'il manque à produire ou acheter.
/// </summary>
public record BesoinCommandeDto(Guid ProduitId, string Libelle, decimal PourAujourdhui, decimal PlusTard,
                                decimal EnStock, decimal AProduire, DateTime? ProchaineDate, int NbCommandes);
