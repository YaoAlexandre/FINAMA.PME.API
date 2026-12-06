using Finama.Core.Entities;
using Finama.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finama.API.Controllers;

/// <summary>Activité des entreprises clientes et relance des inactifs (espace SuperAdmin).</summary>
[ApiController]
[Route("api/superadmin")]
[Authorize(Roles = RolesPlateforme.Equipe)]   // équipe Finama ; les actions sensibles exigent en plus « SuperAdmin »
public class ActiviteClientsController : ControllerBase
{
    private readonly IActiviteClientsService _activite;

    public ActiviteClientsController(IActiviteClientsService activite) => _activite = activite;

    [HttpGet("activite-clients")]
    public async Task<IActionResult> ObtenirActivite(CancellationToken ct)
        => Ok(await _activite.ObtenirActiviteAsync(ct));

    [HttpGet("tableau-de-bord")]
    public async Task<IActionResult> ObtenirTableauDeBord(CancellationToken ct)
        => Ok(await _activite.ObtenirTableauDeBordAsync(ct));

    [HttpPost("tenants/{tenantId:guid}/relancer-inactif")]
    public async Task<IActionResult> RelancerInactif(Guid tenantId, CancellationToken ct)
    {
        try
        {
            await _activite.RelancerInactifAsync(tenantId, ct);
            return Ok(new { message = "E-mail de relance envoyé." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
        catch (HttpRequestException) { return StatusCode(StatusCodes.Status502BadGateway, new { message = "L'e-mail n'a pas pu être envoyé. Réessayez plus tard." }); }
    }
}
