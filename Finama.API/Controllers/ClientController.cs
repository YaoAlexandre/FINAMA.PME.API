using Finama.API.Services;
using Finama.Commerce.Core.DTOs;
using Finama.Commerce.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Finama.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Controllers;

[Authorize]
[ApiController]
[Route("api/commerce/clients")]
public class ClientController : ControllerBase
{
    private readonly IClientService _clients;
    private readonly ILiaisonComptableService _liaison;
    private readonly ILogger<ClientController> _log;
    private readonly AppDbContext _db;

    public ClientController(IClientService clients, ILiaisonComptableService liaison, ILogger<ClientController> log, AppDbContext db)
    {
        _db = db;
        _clients = clients;
        _liaison = liaison;
        _log = log;
    }

    /// <summary>Recherche de clients ; livreurs=true : seulement les livreurs (avec ce qu'ils doivent).</summary>
    [HttpGet]
    public async Task<IActionResult> Rechercher([FromQuery] string? recherche, [FromQuery] bool livreurs, CancellationToken ct)
        => Ok(await _clients.RechercherAsync(recherche, ct, livreurs));

    /// <summary>Toutes les livraisons (livreurId facultatif ; du / au : jours inclus ; par défaut les 30 derniers jours).</summary>
    [HttpGet("livraisons")]
    public async Task<IActionResult> ToutesLivraisons([FromQuery] Guid? livreurId, [FromQuery] DateTime? du, [FromQuery] DateTime? au, CancellationToken ct)
        => Ok(await _clients.LivraisonsAsync(livreurId, du, au, ct));

    /// <summary>Versements reçus des livreurs (livreurId facultatif ; du / au : jours inclus ; par défaut les 30 derniers jours).</summary>
    [HttpGet("versements-livreurs")]
    public async Task<IActionResult> VersementsLivreurs([FromQuery] Guid? livreurId, [FromQuery] DateTime? du, [FromQuery] DateTime? au, CancellationToken ct)
    {
        var liste = await _clients.VersementsLivreursAsync(livreurId, du, au, ct);
        var ids = liste.Select(v => v.UtilisateurId).Distinct().ToList();
        var noms = await _db.Utilisateurs.AsNoTracking().Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => (u.Prenom + " " + u.Nom).Trim(), ct);
        return Ok(liste.Select(v => v with { RecuPar = noms.GetValueOrDefault(v.UtilisateurId) }));
    }

    /// <summary>Livraisons confiées à un livreur (du / au : jours inclus ; par défaut les 30 derniers jours).</summary>
    [HttpGet("{id:guid}/livraisons")]
    public async Task<IActionResult> Livraisons(Guid id, [FromQuery] DateTime? du, [FromQuery] DateTime? au, CancellationToken ct)
        => Ok(await _clients.LivraisonsAsync(id, du, au, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Obtenir(Guid id, CancellationToken ct)
    {
        var detail = await _clients.ObtenirAsync(id, ct);
        return detail == null ? NotFound(new { message = "Client introuvable." }) : Ok(detail);
    }

    [HttpPost]
    public async Task<IActionResult> Creer([FromBody] SaveClientRequest request, CancellationToken ct)
        => Ok(await _clients.CreerAsync(request, ct));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Modifier(Guid id, [FromBody] SaveClientRequest request, CancellationToken ct)
        => Ok(await _clients.ModifierAsync(id, request, ct));

    [HttpPost("{id:guid}/actif")]
    public async Task<IActionResult> DefinirActif(Guid id, [FromQuery] bool actif, CancellationToken ct)
        => Ok(await _clients.DefinirActifAsync(id, actif, ct));

    /// <summary>
    /// Encaisse la dette d'un client ou d'un livreur (ventes à crédit), en tout ou partie.
    /// Route hors de /api/commerce/clients : droit « fin de journée » exigé (PermissionsCommerceMiddleware).
    /// Écriture comptable si la liaison est active (un échec n'annule jamais l'encaissement).
    /// </summary>
    [HttpPost("~/api/commerce/credits/{id:guid}/encaisser")]
    public async Task<IActionResult> EncaisserCredit(Guid id, [FromBody] EncaisserCreditRequest request, CancellationToken ct)
    {
        var reglement = await _clients.EncaisserCreditAsync(id, request, ct);

        var sub = User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
                  ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (Guid.TryParse(sub, out var utilisateurId))
        {
            try { await _liaison.ComptabiliserReglementCreditAsync(reglement.Id, utilisateurId, ct); }
            catch (Exception ex) { _log.LogWarning(ex, "Liaison comptable : règlement crédit {Id}", reglement.Id); }
        }

        return Ok(reglement);
    }
}
