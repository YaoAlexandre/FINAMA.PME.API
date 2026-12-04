using Finama.API.Services;
using Finama.Commerce.Core.DTOs;
using Finama.Commerce.Infrastructure.Services;
using Finama.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finama.API.Controllers;

[Authorize]
[ApiController]
[Route("api/commerce/parametres")]
public class ParametresController : ControllerBase
{
    private readonly IParametresCommerceService _parametres;
    private readonly AppDbContext _db;

    public ParametresController(IParametresCommerceService parametres, AppDbContext db)
    {
        _parametres = parametres;
        _db = db;
    }

    /// <summary>Lisible par tous les utilisateurs : les écrans s'adaptent aux options activées.</summary>
    [HttpGet]
    public async Task<IActionResult> Obtenir(CancellationToken ct)
        => Ok(await _parametres.ObtenirAsync(ct));

    [HttpPut]
    [Authorize(Policy = "AdminTenant")]
    public async Task<IActionResult> Sauvegarder([FromBody] ParametresCommerceDto dto, CancellationToken ct)
        => Ok(await _parametres.SauvegarderAsync(dto, ct));

    [HttpGet("profils")]
    public IActionResult Profils() => Ok(_parametres.ListerProfils());

    [HttpPost("appliquer-profil")]
    [Authorize(Policy = "AdminTenant")]
    public async Task<IActionResult> AppliquerProfil([FromBody] AppliquerProfilRequest request, CancellationToken ct)
        => Ok(await _parametres.AppliquerProfilAsync(request.Code, ct));

    /// <summary>Réglages du reçu de caisse : lus par la caisse à chaque impression.</summary>
    [HttpGet("recu")]
    public async Task<IActionResult> ObtenirRecu(CancellationToken ct)
        => Ok(await _parametres.ObtenirRecuAsync(ct));

    /// <summary>Personnalisation du reçu : réservée aux abonnés payants.</summary>
    [HttpPut("recu")]
    [Authorize(Policy = "AdminTenant")]
    public async Task<IActionResult> SauvegarderRecu([FromBody] ParametresRecuDto dto, CancellationToken ct)
    {
        if (!await _db.EstPayantAsync(User, ct)) return AccesAbonnement.Refus();
        return Ok(await _parametres.SauvegarderRecuAsync(dto, ct));
    }
}
