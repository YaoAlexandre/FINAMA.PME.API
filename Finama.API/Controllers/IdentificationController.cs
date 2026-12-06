using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Controllers;

/// <summary>Fiche d'identification de l'entreprise, reprise en tête des états financiers (liasse SYSCOHADA).</summary>
[ApiController]
[Route("api/entreprise/identification")]
[Authorize]
public class IdentificationController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenant;

    public IdentificationController(AppDbContext db, ITenantContext tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    [HttpGet]
    [Authorize(Policy = Policies.LectureSeule)]
    public async Task<IActionResult> Obtenir(CancellationToken ct)
        => _tenant.TenantId is { } id ? Ok(await FicheAsync(_db, id, ct)) : Unauthorized();

    [HttpPut]
    [Authorize(Policy = Policies.Comptable)]
    public async Task<IActionResult> Enregistrer([FromBody] IdentificationEntrepriseDto r, CancellationToken ct)
    {
        if (_tenant.TenantId is not { } tenantId) return Unauthorized();
        if (r.CapitalSocial is < 0) return BadRequest(new { message = "Le capital social ne peut pas être négatif." });
        if (r.Effectif is < 0) return BadRequest(new { message = "L'effectif ne peut pas être négatif." });
        if (r.Systeme is not (0 or 1)) return BadRequest(new { message = "Système comptable inconnu." });

        var fiche = await _db.IdentificationsEntreprise.FirstOrDefaultAsync(ct);
        if (fiche is null)
        {
            fiche = new IdentificationEntreprise { TenantId = tenantId };
            _db.IdentificationsEntreprise.Add(fiche);
        }

        static string? T(string? v, int max) => string.IsNullOrWhiteSpace(v) ? null : (v.Trim().Length > max ? v.Trim()[..max] : v.Trim());
        fiche.FormeJuridique = T(r.FormeJuridique, 60);
        fiche.Rccm = T(r.Rccm, 60);
        fiche.NumeroCnss = T(r.NumeroCnss, 60);
        fiche.ActivitePrincipale = T(r.ActivitePrincipale, 200);
        fiche.CapitalSocial = r.CapitalSocial;
        fiche.RegimeFiscal = T(r.RegimeFiscal, 60);
        fiche.CentreImpots = T(r.CentreImpots, 120);
        fiche.DateDebutActivite = r.DateDebutActivite?.Date;
        fiche.Effectif = r.Effectif;
        fiche.Dirigeants = T(r.Dirigeants, 1000);
        fiche.ExpertComptable = T(r.ExpertComptable, 200);
        fiche.CommissaireAuxComptes = T(r.CommissaireAuxComptes, 200);
        fiche.Systeme = (SystemeComptable)r.Systeme;
        fiche.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return Ok(new { message = "Fiche d'identification enregistrée." });
    }

    /// <summary>Fiche complète (coordonnées + identification) et liste des rubriques encore vides.</summary>
    internal static async Task<FicheIdentificationDto> FicheAsync(AppDbContext db, Guid tenantId, CancellationToken ct = default)
    {
        var t = await db.Tenants.IgnoreQueryFilters().Include(x => x.Pays).AsNoTracking().FirstAsync(x => x.Id == tenantId, ct);
        var f = await db.IdentificationsEntreprise.AsNoTracking().FirstOrDefaultAsync(ct) ?? new IdentificationEntreprise();

        var dto = new IdentificationEntrepriseDto(f.FormeJuridique, f.Rccm, f.NumeroCnss, f.ActivitePrincipale, f.CapitalSocial,
            f.RegimeFiscal, f.CentreImpots, f.DateDebutActivite, f.Effectif, f.Dirigeants, f.ExpertComptable,
            f.CommissaireAuxComptes, (int)f.Systeme);

        var manquants = new List<string>();
        void Si(bool vide, string libelle) { if (vide) manquants.Add(libelle); }
        Si(string.IsNullOrWhiteSpace(t.NumeroFiscal), "numéro d'identification fiscale");
        Si(string.IsNullOrWhiteSpace(t.Adresse), "adresse du siège");
        Si(string.IsNullOrWhiteSpace(f.FormeJuridique), "forme juridique");
        Si(string.IsNullOrWhiteSpace(f.Rccm), "RCCM");
        Si(string.IsNullOrWhiteSpace(f.ActivitePrincipale), "activité principale");
        Si(string.IsNullOrWhiteSpace(f.RegimeFiscal), "régime fiscal");
        Si(string.IsNullOrWhiteSpace(f.Dirigeants), "dirigeants");

        return new FicheIdentificationDto(t.Nom, null, t.Adresse, t.Telephone, t.Email, t.NumeroFiscal, t.Pays?.Nom,
            string.IsNullOrWhiteSpace(t.DeviseBase) ? "XOF" : t.DeviseBase, dto, manquants);
    }
}
