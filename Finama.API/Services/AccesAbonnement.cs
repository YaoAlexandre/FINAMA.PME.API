using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Finama.API.Services;

/// <summary>
/// Fonctions réservées aux abonnés payants (reçu personnalisable, facture en brouillon, avoir).
/// Une entreprise en essai gratuit (Plan = Trial) les voit verrouillées dans l'application ; l'API refuse
/// l'action avec 403 ABONNEMENT_REQUIS.
/// </summary>
public static class AccesAbonnement
{
    public const string Code = "ABONNEMENT_REQUIS";
    public const string Message = "Cette fonction est disponible avec l'abonnement Finama. Passez à la version payante pour l'utiliser.";

    /// <summary>Vrai hors essai gratuit. Un compte sans entreprise (SuperAdmin) n'est pas limité.</summary>
    public static async Task<bool> EstPayantAsync(this AppDbContext db, ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (!Guid.TryParse(user.FindFirst("tenant_id")?.Value, out var tenantId)) return true;
        var maintenant = DateTime.UtcNow;
        // Formule payante, ou essai dont les fonctions payantes sont ouvertes par le SuperAdmin jusqu'à une date
        return await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(t => t.Id == tenantId && (t.Plan != PlanAbonnement.Trial || t.EssaiProJusquau > maintenant), ct);
    }

    public static ObjectResult Refus() => new(new { statut = 403, code = Code, message = Message }) { StatusCode = StatusCodes.Status403Forbidden };
}
