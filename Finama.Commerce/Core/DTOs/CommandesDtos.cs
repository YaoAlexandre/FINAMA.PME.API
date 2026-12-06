using Finama.Commerce.Core.Domain;

namespace Finama.Commerce.Core.DTOs;

public record CommandeLigneRequest(Guid ProduitId, decimal Quantite);

public record CreerCommandeRequest(Guid MagasinId, Guid? ClientId, IReadOnlyList<CommandeLigneRequest> Lignes,
                                   string? Note = null, Guid? LivreurId = null, string? LieuLivraison = null, decimal FraisLivraison = 0);

public record AnnulerCommandeRequest(string? Motif);

public record CommandeLigneDto(Guid ProduitId, string Libelle, decimal Quantite, decimal PrixUnitaireTTC);

public record CommandeDto(Guid Id, string Numero, Guid MagasinId, DateTime DateCommande, StatutCommande Statut,
                          Guid? ClientId, string? ClientNom, string? ClientTelephone, string? Note,
                          Guid? LivreurId, string? LivreurNom, string? LieuLivraison, decimal FraisLivraison,
                          decimal TotalEstime, Guid? VenteId, string? NumeroTicket, DateTime? DateCloture, string? MotifAnnulation,
                          IReadOnlyList<CommandeLigneDto> Lignes);
