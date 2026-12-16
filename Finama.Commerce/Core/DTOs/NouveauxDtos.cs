using Finama.Commerce.Core.Domain;

namespace Finama.Commerce.Core.DTOs;

// ── Clientèle ──
public record ClientDto(
    Guid Id, string Code, string Nom, TypeClient Type,
    string? Telephone, string? Email, string? Adresse, string? Nif,
    decimal PlafondCredit, decimal SoldeCredit, int PointsFidelite, bool EstActif, bool EstLivreur = false,
    decimal SoldeLivreur = 0, decimal PlafondLivreur = 0, string? Canal = null, string? Commentaire = null, string? Telephone2 = null);

public record SaveClientRequest(
    string Nom, TypeClient Type,
    string? Telephone, string? Email, string? Adresse, string? Nif,
    decimal PlafondCredit, bool EstLivreur = false, decimal PlafondLivreur = 0, string? Canal = null, string? Commentaire = null,
    string? Telephone2 = null);

public record AchatClientDto(Guid VenteId, string NumeroTicket, DateTime DateVente, decimal TotalTTC);

public record MouvementFideliteDto(TypeMouvementFidelite Type, int Points, int SoldeApres, DateTime DateMouvement, string? Motif);

public record ReglementCreditDto(Guid Id, decimal Montant, ModePaiement Mode, string? Reference, DateTime DateReglement, decimal SoldeApres, bool Livraison = false);

/// <summary>Encaissement d'une dette (vente à crédit) : Espèces, Carte (banque) ou Mobile Money.</summary>
/// Livraison : vrai = versement du livreur (argent des livraisons), faux = son crédit client ; null = livraisons s'il en doit.
public record EncaisserCreditRequest(decimal Montant, ModePaiement Mode, string? Reference, bool? Livraison = null);

public record ClientDetailDto(
    ClientDto Client, decimal TotalAchats,
    List<AchatClientDto> DerniersAchats, List<MouvementFideliteDto> Fidelite,
    List<ReglementCreditDto>? Reglements = null);

// ── Caisse ──
public record CaisseDto(Guid Id, string Code, string Libelle, bool SessionOuverte);

/// <summary>Clôture Z à l'aveugle : le caissier ne déclare que ce qu'il a compté ; le théorique est calculé côté serveur.</summary>
public record ClotureAveugleLigneRequest(ModePaiement Mode, decimal MontantDeclare);
public record ClotureAveugleRequest(Guid SessionCaisseId, List<ClotureAveugleLigneRequest> Lignes, string? Commentaire);
/// <summary>Une vente confiée à un livreur : à qui livrer, où, et ce que le livreur doit encaisser.</summary>
/// <summary>Versement d'un livreur (argent des livraisons rapporté au magasin). RecuPar : utilisateur qui l'a encaissé.</summary>
public record VersementLivreurDto(Guid Id, Guid LivreurId, string LivreurNom, decimal Montant, ModePaiement Mode, string? Reference,
                                  DateTime DateReglement, decimal SoldeApres, Guid UtilisateurId, string? RecuPar = null);

public record LivraisonDto(Guid VenteId, string NumeroTicket, DateTime DateVente, StatutVente Statut,
                           string? ClientNom, string? ClientTelephone, string? LieuLivraison,
                           decimal TotalTTC, decimal FraisLivraison, decimal MontantLivreur,
                           Guid? LivreurId = null, string? LivreurNom = null);
