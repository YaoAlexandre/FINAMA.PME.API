using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>
/// Toutes les heures : crée les demandes des dépenses récurrentes (loyer, électricité, salaires…) dont la date
/// de création est arrivée, pour les entreprises qui ont le module Dépenses. Chaque demande suit ensuite le circuit
/// normal (validation automatique sous le seuil, sinon la direction est prévenue).
/// </summary>
public class DepensesRecurrentesService : BackgroundService
{
    private static readonly TimeSpan Intervalle = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<DepensesRecurrentesService> _log;

    public DepensesRecurrentesService(IServiceScopeFactory scopes, ILogger<DepensesRecurrentesService> log)
    {
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stop);   // laisse l'API finir de démarrer (migrations)
        while (!stop.IsCancellationRequested)
        {
            try { await ExecuterTourAsync(stop); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Dépenses récurrentes : tour interrompu"); }
            await Task.Delay(Intervalle, stop);
        }
    }

    private async Task ExecuterTourAsync(CancellationToken ct)
    {
        List<Guid> tenants;
        using (var scope = _scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var limite = DateTime.UtcNow.Date.AddDays(61);   // délai d'avance maximum : 60 jours
            tenants = await db.DepensesRecurrentes.IgnoreQueryFilters()
                .Where(r => !r.IsDeleted && r.Active && r.TenantId != null && r.ProchaineEcheance <= limite)
                .Select(r => r.TenantId!.Value).Distinct().ToListAsync(ct);
            var actifs = await db.Tenants.IgnoreQueryFilters()
                .Where(t => tenants.Contains(t.Id)).Select(t => new { t.Id, t.Modules }).ToListAsync(ct);
            tenants = actifs.Where(t => t.Modules.HasFlag(ModuleFinama.Depenses)).Select(t => t.Id).ToList();
        }

        foreach (var tenantId in tenants)
        {
            using var scope = _scopes.CreateScope();   // un contexte propre par entreprise
            try
            {
                var nb = await scope.ServiceProvider.GetRequiredService<IDepensesService>().GenererEcheancesAsync(tenantId, ct);
                if (nb > 0) _log.LogInformation("Dépenses récurrentes : {Nb} demande(s) créée(s) pour {Tenant}", nb, tenantId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Dépenses récurrentes : entreprise {Tenant}", tenantId); }
        }
    }
}
