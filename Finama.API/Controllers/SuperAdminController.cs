using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = RolesPlateforme.Equipe)]   // équipe Finama ; les actions sensibles exigent en plus « SuperAdmin »
public class SuperAdminController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ISuperAdminService _superAdminService;
    private readonly IJournalAdminService _journal;

    public SuperAdminController(AppDbContext db, ISuperAdminService superAdminService, IJournalAdminService journal)
    {
        _journal = journal;
        _db = db;
        _superAdminService = superAdminService;
    }

    // ===== Entreprises =====

    [HttpGet("tenants")]
    public async Task<IActionResult> ObtenirTousLesTenants()
        => Ok(await _superAdminService.ObtenirTenantsAsync());

    [Authorize(Roles = "SuperAdmin")]
    [HttpPut("tenants/{tenantId:guid}/statut")]
    public async Task<IActionResult> ChangerStatutTenant(Guid tenantId, [FromBody] ChangerStatutTenantRequest request)
    {
        try
        {
            await _superAdminService.ChangerStatutTenantAsync(tenantId, request.EstActif);
            return Ok(new { message = "Statut de l'entreprise mis à jour.", estActif = request.EstActif });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    [HttpPost("tenants/{tenantId:guid}/abonnement")]
    public async Task<IActionResult> ActiverAbonnement(Guid tenantId, [FromBody] ActiverAbonnementRequest request)
    {
        try
        {
            if (request.Montant is < 0)
                return BadRequest(new { message = "Le montant ne peut pas être négatif." });
            // Équipe support : prolonger un essai seulement (ni formule payante ni paiement)
            if (!User.IsInRole("SuperAdmin") && (request.Plan != PlanAbonnement.Trial || request.Montant is > 0))
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Le support peut seulement prolonger un essai. Une formule payante s'active par un super-administrateur." });
            if (!User.IsInRole("SuperAdmin"))
            {
                var planActuel = await _db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId).Select(t => (PlanAbonnement?)t.Plan).FirstOrDefaultAsync();
                if (planActuel is null) return NotFound(new { message = "Entreprise introuvable." });
                if (planActuel != PlanAbonnement.Trial)
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = "Cette entreprise a une formule payante : seul un super-administrateur peut modifier son abonnement." });
                if (request.DureeJours is < 1 or > 90)
                    return BadRequest(new { message = "Le support peut prolonger un essai de 90 jours au plus à la fois." });
            }

            Guid? parId = Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                                        ?? User.FindFirst("sub")?.Value, out var id) ? id : null;
            var parNom = User.FindFirst("nom")?.Value ?? User.FindFirst("email")?.Value;

            await _superAdminService.ActiverAbonnementAsync(tenantId, request, parId, parNom);
            return Ok(new
            {
                message = request.Montant is > 0
                    ? "Abonnement activé, paiement enregistré et reçu envoyé au client."
                    : "Abonnement activé avec succès."
            });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpPut("tenants/{tenantId:guid}/echeance")]
    public async Task<IActionResult> ModifierEcheance(Guid tenantId, [FromBody] ModifierEcheanceRequest request)
    {
        try
        {
            await _superAdminService.ModifierEcheanceAsync(tenantId, request);
            return Ok(new { message = "Formule et date de fin mises à jour." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    /// <summary>Essai des fonctions payantes jusqu'à une date et délai de grâce après l'échéance.</summary>
    [Authorize(Roles = "SuperAdmin")]
    [HttpPut("tenants/{tenantId:guid}/acces-abonnement")]
    public async Task<IActionResult> ModifierAccesAbonnement(Guid tenantId, [FromBody] ModifierAccesAbonnementRequest request)
    {
        try
        {
            await _superAdminService.ModifierAccesAbonnementAsync(tenantId, request);
            return Ok(new { message = "Essai des fonctions payantes et délai de grâce mis à jour." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    // ===== Paiements d'abonnement =====

    /// <summary>Paiements reçus. du / au en UTC (au exclu) ; sans filtre, tous les paiements.</summary>
    [Authorize(Roles = "SuperAdmin")]
    [HttpGet("paiements")]
    public async Task<IActionResult> ObtenirPaiements([FromQuery] DateTime? du, [FromQuery] DateTime? au, [FromQuery] Guid? tenantId)
        => Ok(await _superAdminService.ObtenirPaiementsAsync(du, au, tenantId));

    [Authorize(Roles = "SuperAdmin")]
    [HttpGet("paiements/resume")]
    public async Task<IActionResult> ObtenirResumePaiements()
        => Ok(await _superAdminService.ObtenirResumePaiementsAsync());

    [Authorize(Roles = "SuperAdmin")]
    [HttpDelete("paiements/{paiementId:guid}")]
    public async Task<IActionResult> AnnulerPaiement(Guid paiementId)
    {
        try
        {
            await _superAdminService.AnnulerPaiementAsync(paiementId);
            return Ok(new { message = "Paiement annulé. L'échéance de l'abonnement n'a pas été modifiée." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    // ===== Relance des inscrits qui ne se sont jamais connectés =====

    [HttpGet("prospects-a-relancer")]
    public async Task<IActionResult> ObtenirProspectsARelancer()
        => Ok(await _superAdminService.ObtenirProspectsARelancerAsync());

    [HttpPost("tenants/{tenantId:guid}/relancer")]
    public async Task<IActionResult> RelancerProspect(Guid tenantId)
    {
        try
        {
            await _superAdminService.RelancerProspectAsync(tenantId);
            return Ok(new { message = "E-mail de relance envoyé avec de nouveaux identifiants." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
        catch (HttpRequestException) { return StatusCode(StatusCodes.Status502BadGateway, new { message = "L'e-mail n'a pas pu être envoyé. Réessayez plus tard." }); }
    }

    [HttpGet("tenants/{tenantId:guid}/utilisateurs")]
    public async Task<IActionResult> ObtenirUtilisateursTenant(Guid tenantId)
        => Ok(await _superAdminService.ObtenirUtilisateursTenantAsync(tenantId));

    // ===== Utilisateurs =====

    [Authorize(Roles = "SuperAdmin")]
    [HttpPut("utilisateurs/{utilisateurId:guid}/statut")]
    public async Task<IActionResult> ChangerStatutUtilisateur(Guid utilisateurId, [FromQuery] bool actif)
    {
        try
        {
            await _superAdminService.ChangerStatutUtilisateurAsync(utilisateurId, actif);
            return Ok(new { message = "Statut de l'utilisateur mis à jour." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("utilisateurs/{utilisateurId:guid}/reinitialiser-mot-de-passe")]
    public async Task<IActionResult> ReinitialiserMotDePasse(Guid utilisateurId)
    {
        try
        {
            await _superAdminService.ReinitialiserMotDePasseAsync(utilisateurId);
            return Ok(new { message = "Mot de passe réinitialisé et envoyé par email." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpDelete("utilisateurs/{utilisateurId:guid}")]
    public async Task<IActionResult> SupprimerUtilisateur(Guid utilisateurId)
    {
        try
        {
            await _superAdminService.SupprimerUtilisateurAsync(utilisateurId);
            return Ok(new { message = "Utilisateur supprimé." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    // ===== Statistiques =====

    [HttpGet("stats")]
    public async Task<IActionResult> ObtenirStatistiquesGlobales()
    {
        var totalTenants = await _db.Set<Tenant>().IgnoreQueryFilters().CountAsync(t => !t.IsDeleted);
        var tenantsActifs = await _db.Set<Tenant>().IgnoreQueryFilters().CountAsync(t => !t.IsDeleted && t.EstActif);
        var totalUtilisateurs = await _db.Set<Utilisateur>().IgnoreQueryFilters().CountAsync(u => !u.IsDeleted);

        return Ok(new
        {
            TotalTenants = totalTenants,
            TenantsActifs = tenantsActifs,
            TenantsSuspendus = totalTenants - tenantsActifs,
            TotalUtilisateurs = totalUtilisateurs
        });
    }

    // ===== Demandes d'accès =====

    [HttpGet("demandes-acces")]
    public async Task<IActionResult> GetDemandesAcces()
        => Ok(await _superAdminService.ObtenirDemandesAccesAsync());

    [HttpPost("demandes-acces/{id:guid}/approuver")]
    public async Task<IActionResult> ApprouverDemande(Guid id)
    {
        try
        {
            await _superAdminService.ApprouverDemandeAccesAsync(id);
            return Ok(new { Message = "Demande d'accès approuvée et entreprise créée avec succès." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("demandes-acces/{id:guid}/refuser")]
    public async Task<IActionResult> RefuserDemande(Guid id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] RefuserDemandeRequest? request = null)
    {
        try
        {
            var envoyer = request?.EnvoyerEmail ?? false;
            var mailParti = await _superAdminService.RefuserDemandeAccesAsync(id, request?.Motif, envoyer);
            return Ok(new
            {
                Message = !envoyer ? "Demande d'accès refusée."
                    : mailParti ? "Demande refusée et e-mail envoyé au prospect."
                    : "Demande refusée, mais l'e-mail au prospect n'a pas pu partir."
            });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("tenants/{tenantId:guid}/initialiser-comptabilite")]
    public async Task<IActionResult> InitialiserComptabilite(Guid tenantId)
    {
        try
        {
            var repare = await _superAdminService.InitialiserPlanComptableTenantAsync(tenantId);
            return Ok(new { message = repare == 1 ? "Plan comptable initialisé." : "Rien à faire : tout existe déjà." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpPost("tenants/initialiser-comptabilite")]
    public async Task<IActionResult> InitialiserComptabiliteTous()
    {
        var nb = await _superAdminService.InitialiserPlanComptableTousTenantsAsync();
        return Ok(new { message = $"{nb} entreprise(s) complétée(s)." });
    }

    // ===== Suppression d'une entreprise (essai, doublon, test) =====

    [Authorize(Roles = "SuperAdmin")]
    [HttpDelete("tenants/{tenantId:guid}")]
    public async Task<IActionResult> SupprimerTenant(Guid tenantId, [FromBody] SupprimerTenantRequest request)
    {
        try
        {
            await _superAdminService.SupprimerTenantAsync(tenantId, request.ConfirmationNom);
            return Ok(new { message = "Entreprise supprimée. Ses utilisateurs ne peuvent plus se connecter." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    // ===== Message à tous les clients =====

    [Authorize(Roles = "SuperAdmin")]
    [HttpGet("messages/destinataires")]
    public async Task<IActionResult> CompterDestinataires([FromQuery] string cible = "tous")
    {
        try { return Ok(await _superAdminService.CompterDestinatairesAsync(cible)); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpPost("messages")]
    public async Task<IActionResult> EnvoyerMessageClients([FromBody] MessageClientsRequest request)
    {
        try { return Ok(await _superAdminService.EnvoyerMessageClientsAsync(request)); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    // ===== Journal des actions =====

    /// <summary>Actions SuperAdmin, les plus récentes d'abord. du / au en UTC (au exclu).</summary>
    [HttpGet("journal")]
    public async Task<IActionResult> ObtenirJournal([FromQuery] DateTime? du, [FromQuery] DateTime? au,
        [FromQuery] Guid? tenantId, [FromQuery] string? recherche)
        => Ok(await _journal.ObtenirAsync(du, au, tenantId, recherche));
}
