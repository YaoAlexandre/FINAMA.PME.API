using Finama.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>Symbole de la devise d'une entreprise (celui de son pays, sinon son code devise), pour les messages et notifications.</summary>
public static class DeviseTenant
{
    public static async Task<string> SymboleAsync(AppDbContext db, Guid tenantId, CancellationToken ct = default)
    {
        var d = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId)
            .Select(t => new { Symbole = t.Pays != null ? t.Pays.DeviseSymbole : null, t.DeviseBase })
            .FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(d?.Symbole)) return d!.Symbole!;
        if (!string.IsNullOrWhiteSpace(d?.DeviseBase)) return d!.DeviseBase == "XOF" ? "FCFA" : d.DeviseBase;
        return "FCFA";
    }
}
