using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finama.API.Groupe;

/// <summary>
/// Fonctions du gérant de plusieurs structures : vue d'ensemble, statistiques, accès, copie d'articles,
/// transferts de marchandises et bilan combiné. Chaque service vérifie que la personne est gérant des structures concernées.
/// </summary>
[ApiController]
[Route("api/groupe")]
[Authorize]
public class GroupeController : ControllerBase
{
    private readonly TableauBordGroupeService _tableauBord;
    private readonly GroupeService _groupe;
    private readonly TransfertsStructuresService _transferts;

    public GroupeController(TableauBordGroupeService tableauBord, GroupeService groupe, TransfertsStructuresService transferts)
    {
        _tableauBord = tableauBord;
        _groupe = groupe;
        _transferts = transferts;
    }

    private Guid UserId => GroupeCommun.UtilisateurId(User);
    private Guid? Tenant => GroupeCommun.TenantCourant(User);
    private string UserNom => User.FindFirst("nom")?.Value ?? "";

    [HttpGet("tableau-bord")]
    public async Task<IActionResult> TableauBord(CancellationToken ct) => Ok(await _tableauBord.ObtenirAsync(UserId, Tenant, ct));

    [HttpGet("statistiques")]
    public async Task<IActionResult> Statistiques(CancellationToken ct) => Ok(await _groupe.StatistiquesAsync(UserId, ct));

    // ── Accès ──
    [HttpGet("acces")]
    public async Task<IActionResult> Acces(CancellationToken ct) => Ok(await _groupe.AccesAsync(UserId, Tenant, ct));

    [HttpPost("acces")]
    public async Task<IActionResult> DonnerAcces([FromBody] DonnerAccesGroupeRequest r)
    {
        await _groupe.DonnerAccesAsync(UserId, r);
        return Ok(new { message = "Accès donné." });
    }

    [HttpDelete("acces/{utilisateurId:guid}")]
    public async Task<IActionResult> RetirerAcces(Guid utilisateurId, CancellationToken ct)
    {
        await _groupe.RetirerAccesAsync(UserId, utilisateurId, ct);
        return Ok(new { message = "Accès retiré." });
    }

    // ── Copie d'articles vers la structure ouverte ──
    [HttpGet("articles/apercu")]
    public async Task<IActionResult> ApercuCopie([FromQuery] Guid source, CancellationToken ct)
        => Ok(await _groupe.ApercuCopieAsync(UserId, source, Tenant, ct));

    [HttpPost("articles/copier")]
    public async Task<IActionResult> CopierArticles([FromBody] CopierArticlesRequest r, CancellationToken ct)
        => Ok(await _groupe.CopierArticlesAsync(UserId, r, Tenant, ct));

    // ── Transferts de marchandises ──
    [HttpGet("transferts")]
    public async Task<IActionResult> Transferts(CancellationToken ct) => Ok(await _transferts.ListeAsync(Tenant, ct));

    [HttpGet("transferts/magasins")]
    public async Task<IActionResult> Magasins(CancellationToken ct) => Ok(await _transferts.MagasinsAsync(ct));

    [HttpGet("transferts/articles")]
    public async Task<IActionResult> ArticlesTransfert([FromQuery] Guid magasinId, [FromQuery] string? recherche, CancellationToken ct)
        => Ok(await _transferts.ArticlesAsync(magasinId, recherche, ct));

    [HttpPost("transferts")]
    public async Task<IActionResult> Envoyer([FromBody] EnvoyerTransfertRequest r, CancellationToken ct)
        => Ok(await _transferts.EnvoyerAsync(UserId, UserNom, Tenant, r, ct));

    [HttpPost("transferts/{id:guid}/recevoir")]
    public async Task<IActionResult> Recevoir(Guid id, [FromBody] RecevoirTransfertRequest r, CancellationToken ct)
        => Ok(await _transferts.RecevoirAsync(UserId, UserNom, Tenant, id, r, ct));

    [HttpPost("transferts/{id:guid}/annuler")]
    public async Task<IActionResult> Annuler(Guid id, CancellationToken ct)
    {
        await _transferts.AnnulerAsync(UserId, Tenant, id, ct);
        return Ok(new { message = "Transfert annulé : le stock est revenu dans le magasin de départ." });
    }

    // ── Bilan combiné ──
    [HttpGet("bilan-combine")]
    public async Task<IActionResult> BilanCombine([FromQuery] int? annee, [FromQuery] string? devise, CancellationToken ct)
        => Ok(await _groupe.BilanCombineAsync(UserId, annee, devise, ct));
}
