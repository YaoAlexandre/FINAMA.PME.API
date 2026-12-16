using Finama.Commerce.Core.Domain;

namespace Finama.Commerce.Core.DTOs;

/// <summary>Ce qu'on peut encore rendre sur un ticket, avec les retours déjà faits.</summary>
public record RetourPossibleDto(
    Guid VenteId, string NumeroTicket, DateTime DateVente, bool Annule,
    string? ClientNom, string? LivreurNom, decimal TotalTTC,
    /// <summary>Part du ticket payée à crédit (ou « payé au livreur ») encore déductible de la dette.</summary>
    decimal CreditDeductible,
    /// <summary>Vrai si l'utilisateur a une caisse ouverte : les espèces remboursées en sortiront.</summary>
    bool CaisseOuverte,
    string? Blocage,
    List<LigneRetourPossibleDto> Lignes,
    List<RetourVenteDto> Retours);

public record LigneRetourPossibleDto(Guid VenteLigneId, string Libelle, decimal QuantiteVendue, decimal QuantiteRendue, decimal PrixUnitaireNet);

public record LigneRetourRequest(Guid VenteLigneId, decimal Quantite);

public record CreerRetourRequest(List<LigneRetourRequest> Lignes, ModePaiement Mode, string Motif, string? GerantEmail = null, string? GerantMotDePasse = null);

public record RetourVenteDto(Guid Id, string Numero, DateTime DateRetour, string Motif, ModePaiement Mode, decimal TotalTTC,
    string SaisiParNom, bool DepuisCaisse, List<RetourVenteLigneDto> Lignes);

public record RetourVenteLigneDto(string Libelle, decimal Quantite, decimal MontantTTC);

public record ResultatRetourDto(RetourVenteDto Retour, string Message);
