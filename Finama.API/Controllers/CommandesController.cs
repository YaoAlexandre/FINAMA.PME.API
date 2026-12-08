using Finama.API.Services;
using Finama.Commerce.Core.Domain;
using Finama.Commerce.Core.DTOs;
using Finama.Commerce.Infrastructure.Services;
using Finama.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finama.API.Controllers;

/// <summary>
/// Commandes clients (abonnés payants) : réserver des articles avant la vente finale.
/// La vente finale se fait à la caisse (POST api/commerce/pos/ventes avec CommandeId).
/// </summary>
[ApiController]
[Route("api/commerce/commandes")]
[Authorize(Policy = Policies.Commercial)]
public class CommandesController : ControllerBase
{
    private readonly ICommandeService _commandes;
    private readonly AppDbContext _db;

    public CommandesController(ICommandeService commandes, AppDbContext db)
    {
        _commandes = commandes;
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> Lister([FromQuery] StatutCommande? statut, [FromQuery] Guid? magasinId, CancellationToken ct)
        => Ok(await _commandes.ListerAsync(statut, magasinId, ct));

    [HttpGet("en-attente/nombre")]
    public async Task<IActionResult> NombreEnAttente([FromQuery] Guid? magasinId, CancellationToken ct)
        => Ok(new { nombre = await _commandes.NombreEnAttenteAsync(magasinId, ct) });

    /// <summary>Par article : commandé, en stock, à produire (commandes en attente du point de vente).</summary>
    [HttpGet("besoins")]
    public async Task<IActionResult> Besoins([FromQuery] Guid? magasinId, CancellationToken ct)
        => Ok(await _commandes.BesoinsAsync(magasinId, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Obtenir(Guid id, CancellationToken ct)
        => await _commandes.ObtenirAsync(id, ct) is { } c ? Ok(c) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Creer([FromBody] CreerCommandeRequest request, CancellationToken ct)
    {
        if (!await _db.EstPayantAsync(User, ct)) return AccesAbonnement.Refus();
        return Ok(await _commandes.CreerAsync(request, ct));
    }

    [HttpPost("{id:guid}/annuler")]
    public async Task<IActionResult> Annuler(Guid id, [FromBody] AnnulerCommandeRequest request, CancellationToken ct)
        => Ok(await _commandes.AnnulerAsync(id, request.Motif, ct));

    /// <summary>Change la date « pour le » d'une commande en attente (null = tout de suite).</summary>
    [HttpPost("{id:guid}/date")]
    public async Task<IActionResult> ChangerDate(Guid id, [FromBody] ChangerDateCommandeRequest request, CancellationToken ct)
        => Ok(await _commandes.ChangerDateAsync(id, request.DatePrevue, ct));
}
