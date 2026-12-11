using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finama.API.Emecef;

/// <summary>
/// e-MECeF (facture normalisée DGI, Bénin) :
///  • réglages (IFU, jeton, test / production, régime TPS) — réservés à l'administrateur ;
///  • test de connexion à la DGI ;
///  • tickets non normalisés (DGI injoignable) et renvoi.
/// </summary>
[ApiController]
[Route("api/commerce/emecef")]
[Authorize(Policy = Policies.Commercial)]
public class EmecefController(EmecefService emecef) : ControllerBase
{
    [HttpGet("parametres")]
    public async Task<IActionResult> Parametres(CancellationToken ct) => Ok(await emecef.ParametresAsync(ct));

    [HttpPut("parametres")]
    [Authorize(Policy = Policies.AdminTenant)]
    public async Task<IActionResult> Enregistrer([FromBody] EnregistrerEmecefRequest r, CancellationToken ct)
        => Ok(await emecef.EnregistrerAsync(r, ct));

    [HttpPost("tester")]
    [Authorize(Policy = Policies.AdminTenant)]
    public async Task<IActionResult> Tester(CancellationToken ct) => Ok(await emecef.TesterAsync(ct));

    [HttpGet("en-erreur")]
    public async Task<IActionResult> EnErreur(CancellationToken ct) => Ok(await emecef.EnErreurAsync(ct));

    [HttpPost("ventes/{venteId:guid}/renvoyer")]
    public async Task<IActionResult> Renvoyer(Guid venteId, CancellationToken ct)
        => Ok(await emecef.RenvoyerAsync(venteId, CancellationToken.None));

    /// <summary>Infos e-MECeF d'un ticket (réimpression depuis la caisse).</summary>
    [HttpGet("ventes/{venteId:guid}")]
    public async Task<IActionResult> Infos(Guid venteId, CancellationToken ct)
        => await emecef.InfosAsync(venteId, ct) is { } infos ? Ok(infos) : NoContent();
}
