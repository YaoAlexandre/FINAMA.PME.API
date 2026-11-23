using System.Security.Claims;
using Finama.API.Services;
using Finama.Core.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finama.API.Controllers;

/// <summary>Lettrage des comptes de tiers et balance âgée.</summary>
[ApiController]
[Route("api/lettrage")]
[Authorize]
public class LettrageController : ControllerBase
{
    private readonly ILettrageService _service;
    public LettrageController(ILettrageService service) => _service = service;

    [HttpGet("comptes")]
    [Authorize(Policy = Policies.LectureSeule)]
    public async Task<IActionResult> Comptes([FromQuery] Guid exerciceId, CancellationToken ct) => Ok(await _service.ComptesAsync(exerciceId, ct));

    [HttpGet("lignes")]
    [Authorize(Policy = Policies.LectureSeule)]
    public async Task<IActionResult> Lignes([FromQuery] Guid exerciceId, [FromQuery] Guid compteId, [FromQuery] bool inclureLettrees = false, CancellationToken ct = default)
        => Ok(await _service.LignesAsync(exerciceId, compteId, inclureLettrees, ct));

    [HttpPost]
    [Authorize(Policy = Policies.Saisie)]
    public async Task<IActionResult> Lettrer([FromBody] LettrerRequest r, CancellationToken ct) => Ok(await _service.LettrerAsync(r.LigneIds, ct));

    [HttpDelete]
    [Authorize(Policy = Policies.Saisie)]
    public async Task<IActionResult> Delettrer([FromQuery] Guid compteId, [FromQuery] string code, CancellationToken ct)
        => Ok(await _service.DelettrerAsync(compteId, code, ct));

    [HttpPost("automatique")]
    [Authorize(Policy = Policies.Saisie)]
    public async Task<IActionResult> Automatique([FromQuery] Guid exerciceId, [FromQuery] Guid compteId, CancellationToken ct)
        => Ok(await _service.LettrageAutomatiqueAsync(exerciceId, compteId, ct));

    /// <summary>type = clients ou fournisseurs ; date de référence par défaut : aujourd'hui.</summary>
    [HttpGet("balance-agee")]
    [Authorize(Policy = Policies.LectureSeule)]
    public async Task<IActionResult> BalanceAgee([FromQuery] Guid exerciceId, [FromQuery] string type = "clients", [FromQuery] DateTime? date = null, CancellationToken ct = default)
        => Ok(await _service.BalanceAgeeAsync(exerciceId, type == "fournisseurs", date ?? DateTime.Today, ct));
}

/// <summary>Rapprochement des comptes de banque avec les relevés.</summary>
[ApiController]
[Route("api/rapprochement")]
[Authorize]
public class RapprochementController : ControllerBase
{
    private readonly IRapprochementService _service;
    public RapprochementController(IRapprochementService service) => _service = service;

    [HttpGet("comptes")]
    [Authorize(Policy = Policies.LectureSeule)]
    public async Task<IActionResult> Comptes(CancellationToken ct) => Ok(await _service.ComptesAsync(ct));

    [HttpGet]
    [Authorize(Policy = Policies.LectureSeule)]
    public async Task<IActionResult> Etat([FromQuery] Guid compteId, [FromQuery] DateTime? dateReleve, CancellationToken ct)
        => Ok(await _service.EtatAsync(compteId, dateReleve ?? DateTime.Today, ct));

    [HttpPost]
    [Authorize(Policy = Policies.Saisie)]
    public async Task<IActionResult> Enregistrer([FromBody] EnregistrerRapprochementRequest r, CancellationToken ct)
        => Ok(await _service.EnregistrerAsync(r, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.Comptable)]
    public async Task<IActionResult> Annuler(Guid id, CancellationToken ct)
    {
        await _service.AnnulerAsync(id, ct);
        return Ok(new { message = "Rapprochement annulé : ses lignes sont de nouveau à pointer." });
    }
}

/// <summary>Déclaration de TVA et écriture de liquidation.</summary>
[ApiController]
[Route("api/tva")]
[Authorize]
public class TvaController : ControllerBase
{
    private readonly ITvaService _service;
    public TvaController(ITvaService service) => _service = service;

    /// <summary>Période par défaut : le mois précédent.</summary>
    [HttpGet("declaration")]
    [Authorize(Policy = Policies.LectureSeule)]
    public async Task<IActionResult> Declaration([FromQuery] DateTime? du, [FromQuery] DateTime? au, CancellationToken ct)
    {
        var (d, a) = Periode(du, au);
        return Ok(await _service.DeclarationAsync(d, a, ct));
    }

    [HttpPost("liquider")]
    [Authorize(Policy = Policies.Comptable)]
    public async Task<IActionResult> Liquider([FromQuery] DateTime? du, [FromQuery] DateTime? au, CancellationToken ct)
    {
        var (d, a) = Periode(du, au);
        var id = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value, out var g)
            ? g : throw new UnauthorizedAccessException("Utilisateur non identifié.");
        return Ok(await _service.LiquiderAsync(d, a, id, ct));
    }

    private static (DateTime, DateTime) Periode(DateTime? du, DateTime? au)
    {
        var debutMois = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var d = du?.Date ?? debutMois.AddMonths(-1);
        var a = au?.Date ?? (du is null ? debutMois.AddDays(-1) : new DateTime(d.Year, d.Month, 1).AddMonths(1).AddDays(-1));
        return (d, a);
    }
}
