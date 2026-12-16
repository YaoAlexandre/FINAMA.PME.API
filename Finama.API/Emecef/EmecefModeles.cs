using System.Text.Json.Serialization;

namespace Finama.API.Emecef;

// Contrats de l'API e-MECeF de la DGI du Bénin (SyGMEF-eMCF).
// Doc officielle : https://developper.impots.bj/sygmef-emcf/swagger/v1/swagger.json

public sealed class DemandeFactureDgi
{
    [JsonPropertyName("ifu")] public string Ifu { get; set; } = "";
    [JsonPropertyName("aib")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Aib { get; set; }
    /// <summary>FV facture de vente, FA facture d'avoir (EV / EA : export).</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = "FV";
    [JsonPropertyName("items")] public List<ArticleDgi> Items { get; set; } = [];
    [JsonPropertyName("client")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ClientDgi? Client { get; set; }
    [JsonPropertyName("operator")] public OperateurDgi Operateur { get; set; } = new();
    [JsonPropertyName("payment")] public List<PaiementDgi> Paiements { get; set; } = [];
    /// <summary>Avoir (FA) : code MECeF/DGI de la facture d'origine, sans tirets.</summary>
    [JsonPropertyName("reference")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Reference { get; set; }
}

public sealed class ArticleDgi
{
    [JsonPropertyName("code")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Code { get; set; }
    [JsonPropertyName("name")] public string Nom { get; set; } = "";
    /// <summary>Prix unitaire TTC, entier.</summary>
    [JsonPropertyName("price")] public long Prix { get; set; }
    [JsonPropertyName("quantity")] public double Quantite { get; set; }
    /// <summary>A exonéré, B taxable 18 %, C exportation, D régime d'exception, E TPS, F réservé.</summary>
    [JsonPropertyName("taxGroup")] public string GroupeTaxe { get; set; } = "B";
    [JsonPropertyName("originalPrice")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? PrixOrigine { get; set; }
    [JsonPropertyName("priceModification")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Modification { get; set; }
}

public sealed class ClientDgi
{
    [JsonPropertyName("ifu")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Ifu { get; set; }
    [JsonPropertyName("name")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Nom { get; set; }
    [JsonPropertyName("contact")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Contact { get; set; }
    [JsonPropertyName("address")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Adresse { get; set; }
}

public sealed class OperateurDgi
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("name")] public string Nom { get; set; } = "";
}

public sealed class PaiementDgi
{
    /// <summary>ESPECES, VIREMENT, CARTEBANCAIRE, MOBILEMONEY, CHEQUES, CREDIT, AUTRE.</summary>
    [JsonPropertyName("name")] public string Nom { get; set; } = "ESPECES";
    [JsonPropertyName("amount")] public long Montant { get; set; }
}

public sealed class ReponseFactureDgi
{
    [JsonPropertyName("uid")] public string? Uid { get; set; }
    [JsonPropertyName("total")] public decimal Total { get; set; }
    [JsonPropertyName("errorCode")] public string? CodeErreur { get; set; }
    [JsonPropertyName("errorDesc")] public string? MessageErreur { get; set; }
}

public sealed class ElementsSecuriteDgi
{
    [JsonPropertyName("dateTime")] public string? DateHeure { get; set; }
    [JsonPropertyName("qrCode")] public string? QrCode { get; set; }
    [JsonPropertyName("codeMECeFDGI")] public string? CodeMecef { get; set; }
    [JsonPropertyName("counters")] public string? Compteurs { get; set; }
    [JsonPropertyName("nim")] public string? Nim { get; set; }
    [JsonPropertyName("errorCode")] public string? CodeErreur { get; set; }
    [JsonPropertyName("errorDesc")] public string? MessageErreur { get; set; }
}

public sealed class StatutDgi
{
    [JsonPropertyName("status")] public bool Statut { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
    [JsonPropertyName("ifu")] public string? Ifu { get; set; }
    [JsonPropertyName("nim")] public string? Nim { get; set; }
    [JsonPropertyName("tokenValid")] public DateTime? JetonValideJusquau { get; set; }
    [JsonPropertyName("serverDateTime")] public DateTime? DateServeur { get; set; }
    [JsonPropertyName("pendingRequestsCount")] public int DemandesEnAttente { get; set; }
}
