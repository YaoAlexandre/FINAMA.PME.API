using Finama.Commerce.Infrastructure.Services;
using Finama.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Controllers;

/// <summary>
/// Fin de journée de la caisse. Réservé à l'administrateur : le journal révèle les montants
/// théoriques, qui doivent rester cachés au caissier pendant la clôture à l'aveugle.
/// </summary>
[ApiController]
[Route("api/commerce/pos/journal")]
[Authorize(Policy = Policies.FinJournee)]
public class JournalVentesController : ControllerBase
{
    private readonly IJournalVentesService _journal;
    private readonly AppDbContext _db;

    public JournalVentesController(IJournalVentesService journal, AppDbContext db)
    {
        _journal = journal;
        _db = db;
    }

    /// <summary>GET api/commerce/pos/journal?date=2026-10-16&amp;magasinId=… (date et magasin facultatifs).</summary>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] DateOnly? date, [FromQuery] Guid? magasinId, CancellationToken ct)
    {
        var journal = await _journal.ObtenirJournalAsync(date ?? DateOnly.FromDateTime(DateTime.UtcNow), magasinId, ct);
        if (journal.Offerts is not { Count: > 0 } offerts) return Ok(journal);

        // Ventes offertes : nom du caissier et de qui a validé la remise (les utilisateurs sont hors du module Commerce)
        var ids = offerts.Select(o => o.CaissierId)
            .Concat(offerts.Where(o => o.ValideParId.HasValue).Select(o => o.ValideParId!.Value))
            .Distinct().ToList();
        var noms = await _db.Utilisateurs.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.Prenom, u.Nom })
            .ToDictionaryAsync(u => u.Id, u => $"{u.Prenom} {u.Nom}".Trim(), ct);

        return Ok(journal with
        {
            Offerts = offerts.Select(o => o with
            {
                Caissier = noms.GetValueOrDefault(o.CaissierId),
                ValidePar = o.ValideParId is { } v ? noms.GetValueOrDefault(v) : null
            }).ToList()
        });
    }
}
