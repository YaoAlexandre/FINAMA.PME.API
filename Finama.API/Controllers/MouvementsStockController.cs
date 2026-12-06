using Finama.API.Services;
using Finama.Commerce.Application.Common;
using Finama.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finama.API.Controllers;

/// <summary>
/// Entrées et sorties de stock (journal des mouvements). Droits : PermissionsCommerceMiddleware
/// (gérer le stock, faire les inventaires ou voir la fin de journée).
/// </summary>
[Authorize]
[ApiController]
[Route("api/commerce/stock/mouvements")]
public class MouvementsStockController : ControllerBase
{
    private readonly ICommerceDbContext _commerce;
    private readonly AppDbContext _db;

    public MouvementsStockController(ICommerceDbContext commerce, AppDbContext db)
    {
        _commerce = commerce;
        _db = db;
    }

    /// <summary>GET api/commerce/stock/mouvements?du=2026-12-06&amp;au=2026-12-06&amp;magasinId=… (par défaut : aujourd'hui, tous les magasins).</summary>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] DateOnly? du, [FromQuery] DateOnly? au, [FromQuery] Guid? magasinId, CancellationToken ct)
    {
        var fin = au ?? DateOnly.FromDateTime(DateTime.UtcNow);
        try { return Ok(await RapportMouvementsStock.ObtenirAsync(_commerce, _db, du ?? fin, fin, magasinId, ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }
}
