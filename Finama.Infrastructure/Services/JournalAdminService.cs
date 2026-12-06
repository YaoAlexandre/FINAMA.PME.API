using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Finama.Infrastructure.Services;

/// <summary>Journal des actions SuperAdmin : qui a fait quoi, sur quelle entreprise, quand.</summary>
public interface IJournalAdminService
{
    /// <summary>Enregistre une action. Ne fait jamais échouer l'action elle-même.</summary>
    Task NoterAsync(string action, string? cible = null, Guid? tenantId = null, string? details = null);

    Task<List<JournalAdminDto>> ObtenirAsync(DateTime? du, DateTime? au, Guid? tenantId, string? recherche, int max = 300);

    /// <summary>Nom et e-mail de l'administrateur connecté (pour les envois « test »).</summary>
    (Guid? Id, string? Nom, string? Email) Auteur();
}

public class JournalAdminService : IJournalAdminService
{
    private readonly AppDbContext _db;
    private readonly IHttpContextAccessor _http;

    public JournalAdminService(AppDbContext db, IHttpContextAccessor http)
    {
        _db = db;
        _http = http;
    }

    public (Guid? Id, string? Nom, string? Email) Auteur()
    {
        var user = _http.HttpContext?.User;
        var idTexte = user?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user?.FindFirst("sub")?.Value;
        Guid? id = Guid.TryParse(idTexte, out var g) ? g : null;
        var email = user?.FindFirst(ClaimTypes.Email)?.Value ?? user?.FindFirst("email")?.Value;
        return (id, user?.FindFirst("nom")?.Value ?? email, email);
    }

    public async Task NoterAsync(string action, string? cible = null, Guid? tenantId = null, string? details = null)
    {
        JournalAdmin? ligne = null;
        try
        {
            var (id, nom, _) = Auteur();
            _db.JournalAdmin.Add(ligne = new JournalAdmin
            {
                DateAction = DateTime.UtcNow,
                ParId = id,
                ParNom = Tronquer(nom, 150),
                Action = Tronquer(action, 80)!,
                TenantId = tenantId,
                Cible = Tronquer(cible, 200),
                Details = Tronquer(details, 1000)
            });
            await _db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // La ligne en échec ne doit pas bloquer les enregistrements suivants du même contexte
            if (ligne is not null) _db.Entry(ligne).State = EntityState.Detached;
            System.Diagnostics.Debug.WriteLine($"[JOURNAL WARNING] {action} : {ex.Message}");
        }
    }

    public async Task<List<JournalAdminDto>> ObtenirAsync(DateTime? du, DateTime? au, Guid? tenantId, string? recherche, int max = 300)
    {
        var q = _db.JournalAdmin.AsNoTracking();
        if (du.HasValue) q = q.Where(j => j.DateAction >= du.Value);
        if (au.HasValue) q = q.Where(j => j.DateAction < au.Value);
        if (tenantId.HasValue) q = q.Where(j => j.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(recherche))
        {
            var r = recherche.Trim();
            q = q.Where(j => j.Action.Contains(r) || (j.Cible != null && j.Cible.Contains(r))
                          || (j.Details != null && j.Details.Contains(r)) || (j.ParNom != null && j.ParNom.Contains(r)));
        }

        return await q.OrderByDescending(j => j.DateAction)
            .Take(Math.Clamp(max, 1, 1000))
            .Select(j => new JournalAdminDto(j.Id, j.DateAction, j.ParNom, j.Action, j.TenantId, j.Cible, j.Details))
            .ToListAsync();
    }

    private static string? Tronquer(string? v, int max)
        => v is null ? null : (v.Length <= max ? v : v[..max]);
}
