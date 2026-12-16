using Finama.API.Middleware;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Finama.API.Controllers;

/// <summary>
/// Modules par entreprise.
///  • GET  api/entreprise/modules                      : modules de l'entreprise connectée (menus de l'application)
///  • GET  api/superadmin/tenants/{id}/modules         : SuperAdmin
///  • PUT  api/superadmin/tenants/{id}/modules         : SuperAdmin, effet immédiat (cache vidé)
/// </summary>
[ApiController]
[Authorize]
public class ModulesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IMemoryCache _cache;

    public ModulesController(AppDbContext db, IMemoryCache cache)
    {
        _db = db;
        _cache = cache;
    }

    [HttpGet("api/entreprise/modules")]
    public async Task<IActionResult> MesModules(CancellationToken ct)
    {
        // Compte plateforme (SuperAdmin hors mode support) : aucune donnée d'entreprise
        if (!Guid.TryParse(User.FindFirst("tenant_id")?.Value, out var tenantId))
            return Ok(Dto(ModuleFinama.Aucun, sansEntreprise: true));

        var tenant = await _db.Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => new { t.Modules, t.Plan, t.AbonnementExpireAt, t.EssaiProJusquau, t.JoursGrace })
            .FirstOrDefaultAsync(ct);
        if (tenant is null) return Ok(Dto(ModuleFinama.Aucun, abonnementPayant: false));

        // abonnementPayant : l'application verrouille les fonctions réservées pendant l'essai gratuit,
        // sauf si le SuperAdmin les a ouvertes jusqu'à une date (essai des fonctions payantes).
        // finEssai : date de fin de l'essai gratuit, pour le bandeau « il vous reste X jours ».
        // abonnement : formule, échéance et délai de grâce (page « Mon abonnement » et bandeau d'échéance dépassée).
        var maintenant = DateTime.UtcNow;
        var enEssai = tenant.Plan == PlanAbonnement.Trial;
        var essaiPro = enEssai && tenant.EssaiProJusquau > maintenant;
        var finAcces = tenant.AbonnementExpireAt?.AddDays(tenant.JoursGrace);
        var abonnement = new
        {
            plan = tenant.Plan.ToString(),
            expireAt = tenant.AbonnementExpireAt,
            joursGrace = tenant.JoursGrace,
            finAcces,
            enGrace = tenant.AbonnementExpireAt < maintenant && !(finAcces < maintenant),
            essaiProJusquau = essaiPro ? tenant.EssaiProJusquau : null,
        };
        return Ok(Dto(tenant.Modules, abonnementPayant: !enEssai || essaiPro,
            finEssai: enEssai ? tenant.AbonnementExpireAt : null, abonnement: abonnement));
    }

    [HttpGet("api/superadmin/tenants/{tenantId:guid}/modules")]
    [Authorize(Roles = RolesPlateforme.Equipe)]
    public async Task<IActionResult> Lire(Guid tenantId, CancellationToken ct)
    {
        var tenant = await _db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        return tenant is null ? NotFound(new { message = "Entreprise introuvable." }) : Ok(Dto(tenant.Modules));
    }

    [HttpPut("api/superadmin/tenants/{tenantId:guid}/modules")]
    [Authorize(Roles = "SuperAdmin")]
    public async Task<IActionResult> Modifier(Guid tenantId, [FromBody] ModifierModulesRequest request,
        [FromServices] Finama.Infrastructure.Services.IJournalAdminService journal, CancellationToken ct)
    {
        var tenant = await _db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return NotFound(new { message = "Entreprise introuvable." });

        var modules = (ModuleFinama)request.Modules & ModuleFinama.Valides;   // ignore les bits inconnus
        if ((modules & ModuleFinama.Tous) == ModuleFinama.Aucun)
            return BadRequest(new { message = "Activez au moins un module principal (Compta, Ventes ou Commerce). Pour couper l'accès, suspendez l'entreprise." });

        tenant.Modules = modules;
        await _db.SaveChangesAsync(ct);
        await journal.NoterAsync("Modules modifiés", tenant.Nom, tenant.Id, modules.ToString());
        _cache.Remove(ModulesMiddleware.CleCache(tenantId));   // effet immédiat sur l'API

        return Ok(new { message = $"Modules de « {tenant.Nom} » mis à jour.", modules = (int)modules });
    }

    private static object Dto(ModuleFinama m, bool sansEntreprise = false, bool abonnementPayant = true, DateTime? finEssai = null, object? abonnement = null) => new
    {
        modules = (int)m,
        sansEntreprise,
        abonnementPayant,
        finEssai,
        abonnement,
        comptabilite = m.HasFlag(ModuleFinama.Comptabilite),
        gestionCommerciale = m.HasFlag(ModuleFinama.GestionCommerciale),
        commerce = m.HasFlag(ModuleFinama.Commerce),
        depenses = m.HasFlag(ModuleFinama.Depenses),
    };

    public record ModifierModulesRequest(int Modules);
}
