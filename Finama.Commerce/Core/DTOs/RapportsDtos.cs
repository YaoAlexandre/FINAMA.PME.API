namespace Finama.Commerce.Core.DTOs;

/// <summary>Une ligne du rapport « ventes par canal ». Cle : "_sansclient", "_nonrenseigne" ou le canal normalisé.</summary>
public record VentesCanalLigneDto(string Cle, string Canal, int NbVentes, decimal ChiffreAffaires, decimal Part,
    int NbClientsAcheteurs, int NbClientsFichier, decimal PanierMoyen);

public record VentesParCanalDto(DateOnly Du, DateOnly Au, string? Magasin, int NbVentes, decimal ChiffreAffaires,
    decimal PartClientsIdentifies, List<VentesCanalLigneDto> Canaux);

/// <summary>Une entrée ou sortie de stock. Quantité toujours positive ; Sens = "E" (entrée) ou "S" (sortie).</summary>
public record MouvementStockLigneDto(DateTime Date, string Magasin, string Article, string? Reference, int Type, string TypeLibelle, string Sens,
    decimal Quantite, decimal CoutUnitaire, decimal Valeur, decimal StockApres, string? Detail, string? Par);

/// <summary>Total par type de mouvement (stock initial, ventes, testeurs…).</summary>
public record MouvementStockTotalDto(int Type, string TypeLibelle, string Sens, int NbLignes, decimal Quantite, decimal Valeur);

public record MouvementsStockDto(DateOnly Du, DateOnly Au, string? Magasin,
    decimal QuantiteEntrees, decimal ValeurEntrees, decimal QuantiteSorties, decimal ValeurSorties,
    List<MouvementStockTotalDto> Totaux, List<MouvementStockLigneDto> Lignes, bool Tronque);
