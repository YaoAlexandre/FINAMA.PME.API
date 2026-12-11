using Finama.Core.Entities;

namespace Finama.Commerce.Core.Domain;

/// <summary>État d'un ticket auprès de l'e-MECeF (facture normalisée, Bénin — DGI).</summary>
public enum StatutEmecef
{
    /// <summary>Envoyée à la DGI (uid reçu), pas encore confirmée.</summary>
    EnAttente = 0,
    /// <summary>Confirmée : code MECeF, QR code et compteurs reçus.</summary>
    Normalisee = 1,
    /// <summary>Échec (réseau, jeton, refus DGI) : à renvoyer.</summary>
    Erreur = 2
}

/// <summary>
/// Facture normalisée e-MECeF liée à un ticket de caisse.
/// Type FV = facture de vente ; FA = facture d'avoir (annulation du ticket).
/// </summary>
public class NormalisationEmecef : TenantEntity
{
    public Guid VenteId { get; set; }
    public string TypeFacture { get; set; } = "FV";
    public StatutEmecef Statut { get; set; } = StatutEmecef.EnAttente;
    public bool ModeTest { get; set; }

    /// <summary>Identifiant de la demande chez la DGI (entre l'envoi et la confirmation).</summary>
    public string? Uid { get; set; }
    public string? CodeMecef { get; set; }
    public string? QrCode { get; set; }
    public string? Compteurs { get; set; }
    public string? Nim { get; set; }
    /// <summary>Date et heure données par la DGI (texte tel que reçu).</summary>
    public string? DateMecef { get; set; }
    public decimal? TotalDgi { get; set; }

    public string? MessageErreur { get; set; }
    public int Tentatives { get; set; }
    public DateTime? DateDerniereTentative { get; set; }
}
