using Finama.Core.Entities;

namespace Finama.Commerce.Core.Domain;

public enum ModePaiement { Especes = 1, Carte = 2, MobileMoney = 3, Credit = 4, Points = 5 }
public enum StatutSession { Ouverte = 0, Cloturee = 1 }
public enum StatutVente { Validee = 1, Annulee = 2 }

public class Caisse : TenantEntity
{
    public Guid MagasinId { get; set; }
    public string Code { get; set; } = "";
    public string Libelle { get; set; } = "";
    public bool EstActif { get; set; } = true;
}

public class SessionCaisse : TenantEntity
{
    public Guid CaisseId { get; set; }
    public Guid MagasinId { get; set; }
    public Guid CaissierId { get; set; }
    public DateTime DateOuverture { get; set; }
    public decimal FondDeCaisse { get; set; }
    public StatutSession Statut { get; set; } = StatutSession.Ouverte;
    public DateTime? DateCloture { get; set; }
    public ClotureCaisse? Cloture { get; set; }
}

/// <summary>Clôture Z : le caissier déclare ses montants sans voir le théorique ; le système calcule l'écart après coup.</summary>
public class ClotureCaisse : TenantEntity
{
    public Guid SessionCaisseId { get; set; }
    public DateTime DateCloture { get; set; }
    public decimal TotalDeclare { get; set; }
    public decimal TotalTheorique { get; set; }
    public decimal EcartTotal { get; set; }
    public bool EcartSignale { get; set; }
    public string? Commentaire { get; set; }
    public Guid? ValideParId { get; set; }
    public DateTime? DateValidation { get; set; }
    public List<ClotureCaisseLigne> Lignes { get; set; } = [];
}

public class ClotureCaisseLigne : TenantEntity
{
    public Guid ClotureCaisseId { get; set; }
    public ModePaiement Mode { get; set; }
    public decimal MontantDeclare { get; set; }
    public decimal MontantTheorique { get; set; }
    public decimal Ecart { get; set; }
}

public class Vente : TenantEntity
{
    public Guid MagasinId { get; set; }
    public Guid CaisseId { get; set; }
    public Guid SessionCaisseId { get; set; }
    public Guid CaissierId { get; set; }
    public string NumeroTicket { get; set; } = "";
    public Guid ClientRequestId { get; set; }

    // Vente faite sans réseau puis synchronisée : numéro imprimé sur le ticket papier (ex. HL-C1-261021-0003)
    public bool EstHorsLigne { get; set; }
    public string? NumeroHorsLigne { get; set; }            // idempotence : un renvoi réseau ne crée jamais de doublon
    public DateTime DateVente { get; set; }
    public StatutVente Statut { get; set; } = StatutVente.Validee;
    public Guid? ClientId { get; set; }                  // module 5 (fidélité, vente en compte)
    public decimal TotalHT { get; set; }
    public decimal TotalTVA { get; set; }
    public decimal TotalRemise { get; set; }
    public decimal TotalTTC { get; set; }
    public decimal MontantPaye { get; set; }
    public decimal RenduMonnaie { get; set; }
    public Guid? RemiseAutoriseeParId { get; set; }
    public string? MotifAnnulation { get; set; }
    public Guid? AnnuleParId { get; set; }
    public DateTime? DateAnnulation { get; set; }
    /// <summary>Information libre imprimée sur le ticket (livraison, commande…).</summary>
    [System.ComponentModel.DataAnnotations.MaxLength(200)]
    public string? Note { get; set; }

    // ── Livraison : un livreur emporte la commande ; ce qui est « payé au livreur » est dû par lui, pas par le client ──
    public Guid? LivreurId { get; set; }
    [System.ComponentModel.DataAnnotations.MaxLength(150)]
    public string? LieuLivraison { get; set; }
    /// <summary>Frais de livraison annoncés (information : ils ne s'ajoutent pas au total du ticket).</summary>
    public decimal FraisLivraison { get; set; }
    public List<VenteLigne> Lignes { get; set; } = [];
    public List<Paiement> Paiements { get; set; } = [];
}

public class VenteLigne : TenantEntity
{
    public Guid VenteId { get; set; }
    public Guid ProduitId { get; set; }
    public string Libelle { get; set; } = "";            // instantané : le ticket ne change jamais, même si le produit est modifié
    public string? CodeBarres { get; set; }
    public decimal Quantite { get; set; }
    public decimal PrixUnitaireTTC { get; set; }
    public decimal RemisePourcent { get; set; }
    public decimal RemiseMontant { get; set; }
    public decimal TauxTva { get; set; }
    public decimal MontantHT { get; set; }
    public decimal MontantTVA { get; set; }
    public decimal MontantTTC { get; set; }
    public decimal CoutUnitaire { get; set; }            // CMUP au moment de la vente : base du calcul de marge
}

public class Paiement : TenantEntity
{
    public Guid VenteId { get; set; }
    public Guid SessionCaisseId { get; set; }
    public ModePaiement Mode { get; set; }
    public decimal Montant { get; set; }                 // montant imputé à la vente (net du rendu monnaie)
    public decimal MontantRecu { get; set; }             // espèces tendues, ou montant débité
    public string? Operateur { get; set; }               // Flooz, T-Money, banque...
    public string? Reference { get; set; }
    public DateTime DatePaiement { get; set; }
}

public class SuperviseurPin : TenantEntity
{
    public Guid UtilisateurId { get; set; }
    public string PinHash { get; set; } = "";
    public bool EstActif { get; set; } = true;
    public int TentativesEchouees { get; set; }
    public DateTime? VerrouJusqua { get; set; }
}

public class ParametresCommerce : TenantEntity
{
    public decimal SeuilRemiseSansPinPourcent { get; set; } = 5;
    public decimal RemiseMaxPourcent { get; set; } = 30;
    public decimal SeuilEcartCaisseSignale { get; set; } = 500;
    public string PrefixeTicket { get; set; } = "T";
    public bool AutoriserStockNegatif { get; set; }
    public decimal MontantParPoint { get; set; } = 1000;   // 1 point gagné par tranche de X FCFA (0 = fidélité désactivée)
    public decimal ValeurPointFcfa { get; set; } = 10;     // valeur d'un point à l'utilisation

    // ── Profil d'activité : ce que l'entreprise utilise réellement (rien n'est imposé par défaut) ──
    public string? Activite { get; set; }                  // code du profil appliqué (GENERAL, ALIMENTATION, MODE...) ; null = pas encore configuré
    public bool UtiliseLots { get; set; }                  // lots + date de péremption (sortie FEFO)
    public bool UtiliseVrac { get; set; }                  // vente au poids / à la mesure
    public bool UtiliseLivres { get; set; }                // ISBN, auteur, éditeurs
    public decimal TauxTvaDefaut { get; set; } = 18;       // TVA proposée à la création d'un article

    // ── Reçu de caisse (personnalisation réservée aux abonnés : contrôle dans l'API) ──
    public int RecuLargeurMm { get; set; } = 80;            // 58 ou 80 mm
    public int RecuTailleTexte { get; set; } = 100;        // en % de la taille normale (70 à 200) ; anciens réglages 0, 1, 2 convertis à la lecture
    public int RecuTailleLogoMm { get; set; } = 30;        // hauteur du logo : 20, 30, 40 ou 50 mm (0 = ancien réglage → 30)
    [System.ComponentModel.DataAnnotations.MaxLength(300)]
    public string? RecuEntete { get; set; }                // lignes libres sous l'en-tête (NIF, RCCM, e-mail…)
    [System.ComponentModel.DataAnnotations.MaxLength(300)]
    public string? RecuPied { get; set; }                  // message de bas de ticket (null = « Merci de votre visite ! »)
    public bool RecuAfficherQr { get; set; } = true;
    /// <summary>Lien ouvert par le QR code du ticket (site web, boutique en ligne) ; vide : le QR contient les infos du ticket.</summary>
    [System.ComponentModel.DataAnnotations.MaxLength(300)]
    public string? RecuQrLien { get; set; }
    public bool RecuMentionFacture { get; set; } = true;   // « Ce ticket ne tient pas lieu de facture »
    public bool RecuInfosClient { get; set; } = true;      // adresse, téléphone et NIF du client sous son nom

    // ── e-MECeF (Bénin) : chaque ticket devient une facture normalisée DGI ──
    public bool EmecefActif { get; set; }
    [System.ComponentModel.DataAnnotations.MaxLength(20)]
    public string? EmecefIfu { get; set; }
    /// <summary>Jeton DGI chiffré (jamais renvoyé au navigateur).</summary>
    [System.ComponentModel.DataAnnotations.MaxLength(4000)]
    public string? EmecefJetonChiffre { get; set; }
    public bool EmecefModeTest { get; set; } = true;
    /// <summary>Entreprise au régime TPS : tous les articles en groupe de taxe E.</summary>
    public bool EmecefRegimeTps { get; set; }
}

/// <summary>Numérotation continue des documents (tickets, inventaires), incrémentée atomiquement en SQL.</summary>
public class SequenceDocument : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string Cle { get; set; } = "";
    public int Annee { get; set; }
    public long DernierNumero { get; set; }
}

/// <summary>
/// Argent sorti de la caisse pendant la session (ex. une dépense payée en espèces au fournisseur).
/// Il est retiré des espèces théoriques à la clôture et apparaît sur le rapport Z.
/// </summary>
public class SortieCaisse : TenantEntity
{
    public Guid SessionCaisseId { get; set; }
    public Guid CaisseId { get; set; }
    public DateTime DateSortie { get; set; } = DateTime.UtcNow;
    public decimal Montant { get; set; }
    public string Motif { get; set; } = "";
    public string Source { get; set; } = "DEPENSE";     // origine : DEPENSE (paiement d'un bon de dépense)
    public Guid? SourceId { get; set; }                  // ex. Id du paiement de la dépense
    public string SaisiParNom { get; set; } = "";
}

/// <summary>
/// Retour d'articles sur un ticket (une partie ou tout), possible même après la clôture de la caisse.
/// Le ticket reste tel quel : le retour le complète (stock réintégré, client remboursé ou sa dette diminuée).
/// </summary>
public class RetourVente : TenantEntity
{
    public Guid VenteId { get; set; }
    public string Numero { get; set; } = "";              // R-2026-000001
    public DateTime DateRetour { get; set; }
    public Guid MagasinId { get; set; }
    public Guid? ClientId { get; set; }
    public string Motif { get; set; } = "";
    /// <summary>Remboursement : Espèces, Carte, Mobile Money, ou Crédit (= dette du client ou du livreur diminuée).</summary>
    public ModePaiement Mode { get; set; }
    public decimal TotalHT { get; set; }
    public decimal TotalTVA { get; set; }
    public decimal TotalTTC { get; set; }
    /// <summary>Session de caisse d'où sont sorties les espèces remboursées (null si remboursé hors caisse).</summary>
    public Guid? SessionCaisseId { get; set; }
    public Guid SaisiParId { get; set; }
    public string SaisiParNom { get; set; } = "";
    public Guid AutoriseParId { get; set; }
    public List<RetourVenteLigne> Lignes { get; set; } = [];
}

public class RetourVenteLigne : TenantEntity
{
    public Guid RetourVenteId { get; set; }
    public Guid VenteLigneId { get; set; }
    public Guid ProduitId { get; set; }
    public string Libelle { get; set; } = "";
    public decimal Quantite { get; set; }
    public decimal PrixUnitaireTTC { get; set; }          // prix payé, remise déduite
    public decimal MontantHT { get; set; }
    public decimal MontantTVA { get; set; }
    public decimal MontantTTC { get; set; }
}
