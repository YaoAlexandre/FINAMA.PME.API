using Finama.API.Services;
using Finama.Core.DTOs;
using Finama.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace Finama.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class FacturesController : ControllerBase
{
    private readonly IFactureService _factureService;
    private readonly ILiaisonComptableService _liaison;
    private readonly ILogger<FacturesController> _log;
    private readonly Finama.Infrastructure.Data.AppDbContext _db;
    public FacturesController(IFactureService factureService, ILiaisonComptableService liaison, ILogger<FacturesController> log,
        Finama.Infrastructure.Data.AppDbContext db)
    {
        _factureService = factureService;
        _liaison = liaison;
        _log = log;
        _db = db;
    }

    /// <summary>
    /// Crée une nouvelle facture, émise directement, ou en brouillon (abonnés payants).
    /// </summary>
    [HttpPost]
    [Authorize(Roles = "Comptable, AdminTenant")]
    public async Task<IActionResult> Creer([FromBody] CreerFactureRequest request)
    {
        try
        {
            if (request.Brouillon && !await _db.EstPayantAsync(User)) return AccesAbonnement.Refus();

            var utilisateurId = ObtenirUtilisateurId();
            var result = await _factureService.CreerAsync(request, utilisateurId);

            // Écriture automatique si la liaison comptable est active (un brouillon n'est pas comptabilisé)
            if (!request.Brouillon) await ComptabiliserAsync(result.Id, utilisateurId);

            return CreatedAtAction(nameof(Obtenir), new { id = result.Id }, result);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    /// <summary>Modifie un brouillon (abonnés payants).</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Comptable, AdminTenant")]
    public async Task<IActionResult> Modifier(Guid id, [FromBody] CreerFactureRequest request)
    {
        if (!await _db.EstPayantAsync(User)) return AccesAbonnement.Refus();
        try { return Ok(await _factureService.ModifierBrouillonAsync(id, request)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    /// <summary>Supprime un brouillon (abonnés payants). Une facture émise ne se supprime jamais.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Comptable, AdminTenant")]
    public async Task<IActionResult> Supprimer(Guid id)
    {
        if (!await _db.EstPayantAsync(User)) return AccesAbonnement.Refus();
        try
        {
            await _factureService.SupprimerBrouillonAsync(id);
            return NoContent();
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    /// <summary>Émet un brouillon : numéro définitif, puis écriture comptable si la liaison est active.</summary>
    [HttpPost("{id:guid}/emettre")]
    [Authorize(Roles = "Comptable, AdminTenant")]
    public async Task<IActionResult> Emettre(Guid id)
    {
        try
        {
            var result = await _factureService.EmettreAsync(id);
            await ComptabiliserAsync(result.Id, ObtenirUtilisateurId());
            return Ok(result);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    /// <summary>
    /// Annule une facture émise par un avoir (abonnés payants). Si la liaison comptable est active, la facture
    /// est d'abord comptabilisée si elle ne l'était pas, puis l'avoir passe l'écriture inverse : le solde est nul.
    /// </summary>
    [HttpPost("{id:guid}/avoir")]
    [Authorize(Roles = "Comptable, AdminTenant")]
    public async Task<IActionResult> AnnulerParAvoir(Guid id, [FromBody] AnnulerFactureRequest? request)
    {
        if (!await _db.EstPayantAsync(User)) return AccesAbonnement.Refus();
        try
        {
            var utilisateurId = ObtenirUtilisateurId();
            await ComptabiliserAsync(id, utilisateurId);
            var avoir = await _factureService.AnnulerParAvoirAsync(id, request?.Motif);
            await ComptabiliserAsync(avoir.Id, utilisateurId);
            return Ok(avoir);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    /// <summary>
    /// Corrige une facture émise (abonnés payants) : l'ancienne est annulée par un avoir et remplacée par une
    /// nouvelle facture émise avec la saisie corrigée, en une seule opération. Rien ne change si l'appel échoue.
    /// </summary>
    [HttpPost("{id:guid}/corriger")]
    [Authorize(Roles = "Comptable, AdminTenant")]
    public async Task<IActionResult> Corriger(Guid id, [FromBody] CreerFactureRequest request)
    {
        if (!await _db.EstPayantAsync(User)) return AccesAbonnement.Refus();
        try
        {
            var utilisateurId = ObtenirUtilisateurId();
            await ComptabiliserAsync(id, utilisateurId);            // ancienne facture : comptabilisée avant son avoir
            var (nouvelle, avoirId) = await _factureService.CorrigerAsync(id, request);
            await ComptabiliserAsync(avoirId, utilisateurId);
            await ComptabiliserAsync(nouvelle.Id, utilisateurId);
            return Ok(nouvelle);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    /// <summary>Écriture automatique si la liaison comptable est active (un échec n'annule jamais la facture).</summary>
    private async Task ComptabiliserAsync(Guid factureId, Guid utilisateurId)
    {
        try { await _liaison.ComptabiliserFactureAsync(factureId, utilisateurId); }
        catch (Exception ex) { _log.LogWarning(ex, "Liaison comptable : facture {Id}", factureId); }
    }

    /// <summary>
    /// Liste paginée des factures. inclureAnnulees=false : sans les factures annulées ni les avoirs.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Lister([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] bool inclureAnnulees = true)
    {
        var result = await _factureService.ListerAsync(Math.Max(1, page), Math.Clamp(pageSize, 1, 100), inclureAnnulees);
        return Ok(result);
    }

    /// <summary>
    /// Détail d'une facture.
    /// </summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Obtenir(Guid id)
    {
        try
        {
            var result = await _factureService.ObtenirAsync(id);
            return Ok(result);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Télécharge la facture en PDF.
    /// </summary>
    [HttpGet("{id:guid}/pdf")]
    public async Task<IActionResult> TelechargerPdf(Guid id)
    {
        try
        {
            var pdf = await _factureService.GenererPdfAsync(id);
            var facture = await _factureService.ObtenirAsync(id);
            var nomFichier = $"Facture_{facture.Numero.Replace("-", "_")}.pdf";
            return File(pdf, "application/pdf", nomFichier);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    private Guid ObtenirUtilisateurId()
    {
        // Cherche d'abord "sub" (brut), puis l'alias NameIdentifier au cas où
        var claim = User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
                    ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        return Guid.TryParse(claim, out var id)
            ? id
            : throw new UnauthorizedAccessException("Utilisateur non identifié.");
    }
}
