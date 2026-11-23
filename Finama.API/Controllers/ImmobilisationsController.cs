using System.Security.Claims;
using Finama.API.Services;
using Finama.Core.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finama.API.Controllers;

/// <summary>Registre des immobilisations, plans d'amortissement, dotations annuelles et cessions.</summary>
[ApiController]
[Route("api/immobilisations")]
[Authorize]
public class ImmobilisationsController : ControllerBase
{
    private readonly IImmobilisationsService _service;
    public ImmobilisationsController(IImmobilisationsService service) => _service = service;

    [HttpGet]
    [Authorize(Policy = Policies.LectureSeule)]
    public async Task<IActionResult> Lister([FromQuery] int? annee, CancellationToken ct)
        => Ok(await _service.ListerAsync(annee ?? DateTime.Today.Year, ct));

    [HttpGet("{id:guid}/plan")]
    [Authorize(Policy = Policies.LectureSeule)]
    public async Task<IActionResult> Plan(Guid id, CancellationToken ct) => Ok(await _service.PlanAsync(id, ct));

    [HttpPost]
    [Authorize(Policy = Policies.Saisie)]
    public async Task<IActionResult> Creer([FromBody] ImmobilisationRequest r, CancellationToken ct)
        => Ok(new { id = await _service.CreerAsync(r, ct), message = "Immobilisation enregistrée." });

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.Saisie)]
    public async Task<IActionResult> Modifier(Guid id, [FromBody] ImmobilisationRequest r, CancellationToken ct)
    {
        await _service.ModifierAsync(id, r, ct);
        return Ok(new { message = "Immobilisation modifiée." });
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.Comptable)]
    public async Task<IActionResult> Supprimer(Guid id, CancellationToken ct)
    {
        await _service.SupprimerAsync(id, ct);
        return Ok(new { message = "Immobilisation supprimée." });
    }

    /// <summary>Passe en une écriture (OD, validée) toutes les dotations de l'exercice non encore comptabilisées.</summary>
    [HttpPost("dotations")]
    [Authorize(Policy = Policies.Comptable)]
    public async Task<IActionResult> PasserDotations([FromQuery] Guid exerciceId, CancellationToken ct)
        => Ok(await _service.PasserDotationsAsync(exerciceId, UtilisateurId(), ct));

    [HttpPost("{id:guid}/ceder")]
    [Authorize(Policy = Policies.Comptable)]
    public async Task<IActionResult> Ceder(Guid id, [FromBody] CessionImmobilisationRequest r, CancellationToken ct)
        => Ok(new { message = await _service.CederAsync(id, r, UtilisateurId(), ct) });

    private Guid UtilisateurId()
        => Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value, out var id)
            ? id : throw new UnauthorizedAccessException("Utilisateur non identifié.");
}
