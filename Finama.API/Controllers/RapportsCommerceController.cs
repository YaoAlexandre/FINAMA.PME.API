using Finama.API.Imports;
using Finama.Commerce.Core.Domain;
using Finama.Commerce.Core.DTOs;
using Finama.Commerce.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Controllers;

/// <summary>
/// Rapports du module Commerce. Mêmes droits que la fin de journée (chiffre d'affaires visible).
/// </summary>
[ApiController]
[Route("api/commerce/rapports")]
[Authorize(Policy = Policies.FinJournee)]
public class RapportsCommerceController : ControllerBase
{
    public const string CleSansClient = "_sansclient";
    public const string CleNonRenseigne = "_nonrenseigne";
    private const int JoursMax = 366;

    /// <summary>Libellés soignés des canaux proposés dans la fiche client (« whatsapp », « WhatsApp » et « Whats App » sont regroupés).</summary>
    private static readonly Dictionary<string, string> CanauxConnus = new[]
        { "WhatsApp", "Appel", "SMS", "Facebook", "Instagram", "TikTok", "Boutique" }
        .ToDictionary(LecteurExcel.Normaliser, c => c);

    private readonly CommerceDbContext _db;

    public RapportsCommerceController(CommerceDbContext db) => _db = db;

    /// <summary>
    /// GET api/commerce/rapports/ventes-par-canal?du=2026-12-01&amp;au=2026-12-31&amp;magasinId=…
    /// Ventes validées de la période (bornes incluses, heure de Lomé = UTC), regroupées par canal du client.
    /// </summary>
    [HttpGet("ventes-par-canal")]
    public async Task<IActionResult> VentesParCanal([FromQuery] DateOnly? du, [FromQuery] DateOnly? au, [FromQuery] Guid? magasinId, CancellationToken ct)
    {
        var aujourdhui = DateOnly.FromDateTime(DateTime.UtcNow);
        var fin = au ?? aujourdhui;
        var debut = du ?? new DateOnly(fin.Year, fin.Month, 1);
        if (debut > fin) return BadRequest(new { message = "La date de début doit précéder la date de fin." });
        if (fin.DayNumber - debut.DayNumber >= JoursMax) return BadRequest(new { message = $"Période trop longue : {JoursMax} jours au maximum." });

        var depuis = debut.ToDateTime(TimeOnly.MinValue);
        var jusqua = fin.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var ventes = _db.Ventes.AsNoTracking()
            .Where(v => v.Statut == StatutVente.Validee && v.DateVente >= depuis && v.DateVente < jusqua);
        string? magasin = null;
        if (magasinId is { } mid && mid != Guid.Empty)
        {
            ventes = ventes.Where(v => v.MagasinId == mid);
            magasin = await _db.Magasins.Where(m => m.Id == mid).Select(m => m.Nom).FirstOrDefaultAsync(ct);
        }

        // Regroupement par client côté base, puis par canal en mémoire (le canal est un texte libre à normaliser)
        var parClient = await ventes
            .GroupBy(v => v.ClientId)
            .Select(g => new { ClientId = g.Key, Nb = g.Count(), Total = g.Sum(v => v.TotalTTC) })
            .ToListAsync(ct);

        var canalDesClients = await _db.Clients.AsNoTracking()
            .Where(c => !c.EstLivreur)
            .Select(c => new { c.Id, c.Canal, c.EstActif })
            .ToListAsync(ct);
        var canalParId = canalDesClients.ToDictionary(c => c.Id, c => c.Canal);

        var lignes = new Dictionary<string, (string Libelle, int Nb, decimal Total, int Acheteurs, int Fichier)>();
        void Ajouter(string cle, string libelle, int nb, decimal total, int acheteurs, int fichier)
        {
            var l = lignes.TryGetValue(cle, out var e) ? e : (libelle, 0, 0m, 0, 0);
            lignes[cle] = (l.Item1, l.Item2 + nb, l.Item3 + total, l.Item4 + acheteurs, l.Item5 + fichier);
        }

        foreach (var c in canalDesClients.Where(c => c.EstActif))
        {
            var (cle, libelle) = Classer(c.Canal);
            Ajouter(cle, libelle, 0, 0, 0, 1);
        }
        foreach (var g in parClient)
        {
            if (g.ClientId is not { } id) { Ajouter(CleSansClient, "Sans client (vente au comptoir)", g.Nb, g.Total, 0, 0); continue; }
            var (cle, libelle) = Classer(canalParId.GetValueOrDefault(id));
            Ajouter(cle, libelle, g.Nb, g.Total, 1, 0);
        }

        var nbVentes = parClient.Sum(g => g.Nb);
        var ca = parClient.Sum(g => g.Total);
        var caIdentifie = parClient.Where(g => g.ClientId != null).Sum(g => g.Total);

        var canaux = lignes
            .Select(kv => new VentesCanalLigneDto(kv.Key, kv.Value.Libelle, kv.Value.Nb, kv.Value.Total,
                ca == 0 ? 0 : Math.Round(kv.Value.Total * 100 / ca, 1),
                kv.Value.Acheteurs, kv.Value.Fichier,
                kv.Value.Nb == 0 ? 0 : Math.Round(kv.Value.Total / kv.Value.Nb, 0)))
            // Vrais canaux par chiffre d'affaires décroissant ; « non renseigné » puis « sans client » à la fin
            .OrderBy(l => l.Cle == CleSansClient ? 2 : l.Cle == CleNonRenseigne ? 1 : 0)
            .ThenByDescending(l => l.ChiffreAffaires)
            .ThenByDescending(l => l.NbClientsFichier)
            .ToList();

        return Ok(new VentesParCanalDto(debut, fin, magasin, nbVentes, ca,
            ca == 0 ? 0 : Math.Round(caIdentifie * 100 / ca, 1), canaux));
    }

    private static (string Cle, string Libelle) Classer(string? canal)
    {
        var cle = LecteurExcel.Normaliser(canal ?? "");
        if (cle.Length == 0) return (CleNonRenseigne, "Canal non renseigné");
        if (CanauxConnus.TryGetValue(cle, out var connu)) return (cle, connu);
        var t = canal!.Trim();
        return (cle, char.ToUpperInvariant(t[0]) + t[1..]);
    }
}
