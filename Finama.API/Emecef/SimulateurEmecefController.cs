using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finama.API.Emecef;

/// <summary>
/// Faux serveur e-MECeF de la DGI, pour développer et tester SANS IFU ni jeton.
/// Actif uniquement en environnement Development (404 ailleurs).
/// Pour l'utiliser : Emecef__UrlTest=http://localhost:5046/simulateur-emecef/api/ et le mode test coché.
/// Il reproduit les contrôles principaux de la DGI : IFU, groupes de taxe, total des paiements, référence des avoirs.
/// Jeton « expire » → 401 ; jeton « panne » → 503 (pour tester la caisse quand la DGI est injoignable).
/// </summary>
[ApiController]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("simulateur-emecef/api")]
public class SimulateurEmecefController(IWebHostEnvironment env) : ControllerBase
{
    private sealed record Demande(DemandeFactureDgi Facture, long Total, DateTime Date);

    private static readonly ConcurrentDictionary<string, Demande> EnAttente = new();
    private static readonly ConcurrentDictionary<string, int> Compteurs = new();   // par IFU + type
    private const string Nim = "TS01000001";

    [HttpGet("info/status")]
    public IActionResult Statut()
    {
        if (Refus() is { } refus) return refus;
        return Ok(new
        {
            status = true, version = "simulateur-1.0", ifu = (string?)null, nim = Nim,   // IFU non contrôlé par le simulateur
            tokenValid = DateTime.UtcNow.AddMonths(6), serverDateTime = DateTime.UtcNow,
            pendingRequestsCount = EnAttente.Count
        });
    }

    [HttpPost("invoice")]
    public IActionResult Creer([FromBody] DemandeFactureDgi f)
    {
        if (Refus() is { } refus) return refus;

        string? erreur = null;
        if (f.Ifu?.Length != 13 || !f.Ifu.All(char.IsDigit)) erreur = "IFU invalide (13 chiffres).";
        else if (f.Type is not ("FV" or "FA" or "EV" or "EA")) erreur = "Type de facture invalide.";
        else if (f.Items.Count == 0) erreur = "Aucun article.";
        else if (f.Items.Any(i => i.GroupeTaxe is not ("A" or "B" or "C" or "D" or "E" or "F"))) erreur = "Groupe de taxe invalide.";
        else if (f.Items.Any(i => i.Prix < 0 || i.Quantite <= 0 || string.IsNullOrWhiteSpace(i.Nom))) erreur = "Article invalide (nom, prix ou quantité).";
        else if (f.Type is "FA" or "EA" && f.Reference?.Length != 24) erreur = "Référence de la facture d'origine manquante (24 caractères).";
        else if (string.IsNullOrWhiteSpace(f.Operateur?.Nom)) erreur = "Opérateur manquant.";

        var total = f.Items.Sum(i => (long)Math.Round(i.Prix * i.Quantite));
        if (erreur is null && f.Paiements.Sum(p => p.Montant) != total)
            erreur = $"La somme des paiements ({f.Paiements.Sum(p => p.Montant)}) ne correspond pas au total ({total}).";
        if (erreur is not null) return Ok(new { errorCode = "1", errorDesc = erreur });

        var uid = Guid.NewGuid().ToString();
        EnAttente[uid] = new Demande(f, total, DateTime.UtcNow);

        // Totaux par groupe (taa…taf = montant, hab/vab… = HT/TVA du groupe B), comme la DGI
        long Groupe(string g) => f.Items.Where(i => i.GroupeTaxe == g).Sum(i => (long)Math.Round(i.Prix * i.Quantite));
        var b = Groupe("B");
        var hab = (long)Math.Round(b / 1.18m);
        return Ok(new
        {
            uid, ta = 0, tb = 18, tc = 0, td = 18, te = 0, tf = 0,
            taa = Groupe("A"), tab = b, tac = Groupe("C"), tad = Groupe("D"), tae = Groupe("E"), taf = Groupe("F"),
            hab, vab = b - hab, aib = 0, ts = 0, total
        });
    }

    [HttpPut("invoice/{uid}/confirm")]
    public IActionResult Confirmer(string uid)
    {
        if (Refus() is { } refus) return refus;
        if (!EnAttente.TryRemove(uid, out var d) || DateTime.UtcNow - d.Date > TimeSpan.FromMinutes(2))
            return Ok(new { errorCode = "20", errorDesc = "Demande introuvable ou expirée." });

        var cle = $"{d.Facture.Ifu}:{d.Facture.Type}";
        var n = Compteurs.AddOrUpdate(cle, 1, (_, v) => v + 1);
        var total = Compteurs.Where(c => c.Key.StartsWith(d.Facture.Ifu + ":")).Sum(c => c.Value);
        var code = "TEST" + string.Concat(Enumerable.Range(0, 20).Select(_ => "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"[Random.Shared.Next(32)]));
        var codeAffiche = string.Join("-", Enumerable.Range(0, 6).Select(i => code.Substring(i * 4, 4)));
        var maintenant = DateTime.UtcNow.AddHours(1);   // heure du Bénin
        return Ok(new
        {
            dateTime = maintenant.ToString("dd/MM/yyyy HH:mm:ss"),
            qrCode = $"F;{Nim};{code};{d.Facture.Ifu};{maintenant:yyyyMMddHHmmss}",
            codeMECeFDGI = codeAffiche,
            counters = $"{n}/{total} {d.Facture.Type}",
            nim = Nim
        });
    }

    [HttpPut("invoice/{uid}/cancel")]
    public IActionResult Abandonner(string uid)
    {
        if (Refus() is { } refus) return refus;
        EnAttente.TryRemove(uid, out _);
        return Ok(new { dateTime = DateTime.UtcNow.ToString("dd/MM/yyyy HH:mm:ss") });
    }

    private IActionResult? Refus()
    {
        if (!env.IsDevelopment()) return NotFound();
        var auth = Request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ") || auth.Length < 12 || auth.EndsWith(" expire")) return Unauthorized();
        if (auth.EndsWith(" panne")) return StatusCode(503);
        return null;
    }
}
