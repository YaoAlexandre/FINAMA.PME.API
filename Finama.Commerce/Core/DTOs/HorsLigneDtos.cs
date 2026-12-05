namespace Finama.Commerce.Core.DTOs;

/// <summary>Options d'enregistrement d'une vente (ventes faites sans réseau puis synchronisées).</summary>
/// <param name="RemiseAutoriseeParId">Gérant qui a validé les remises au-delà du seuil (vérifié par l'API, comme une annulation).</param>
public sealed record OptionsVente(bool HorsLigne, DateTime? DateVente, string? NumeroHorsLigne, Guid? RemiseAutoriseeParId = null);

/// <summary>Vente faite en caisse sans connexion, envoyée au retour du réseau.</summary>
public sealed record VenteHorsLigneRequest(CreerVenteRequest Vente, DateTime DateVenteLocale, string NumeroHorsLigne);

public sealed record ResultatVenteHorsLigne(Guid VenteId, string NumeroTicket, string NumeroHorsLigne, IReadOnlyList<string> StocksNegatifs);
