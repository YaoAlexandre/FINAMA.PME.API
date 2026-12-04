using Finama.API.Services;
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
[Authorize(Roles = "AdminTenant,Comptable,SuperAdmin")] // Sécurisé par tes rôles natifs !
public class EntrepriseController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public EntrepriseController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet("profil")]
    public async Task<IActionResult> GetProfil()
    {
        // 1. Récupérer l'ID de l'entreprise depuis le jeton de sécurité
        var tenantId = _tenantContext.TenantId;
        if (tenantId == null)
        {
            return Unauthorized("Contexte d'entreprise introuvable.");
        }

        // 2. Chercher les informations de l'entreprise dans ta table Tenants
        // Utilise IgnoreQueryFilters au besoin si ton entité Tenant elle-même subit son propre filtre.
        var entreprise = await _db.Tenants
            .IgnoreQueryFilters()
            .Include(t => t.Pays)
            .FirstOrDefaultAsync(t => t.Id == tenantId);

        if (entreprise == null)
        {
            return NotFound("Entreprise non enregistrée sur la plateforme.");
        }

        // 3. Mapper vers les propriétés attendues par l'UI de ton application
        // Note : Adapte les fallbacks (comme "Togo", "XOF", 18) selon les vraies colonnes de ta table Tenant
        var model = new
        {
            Id = entreprise.Id,
            Nom = entreprise.Nom,
            Adresse = entreprise.Adresse,
            NumeroFiscal = entreprise.NumeroFiscal,
            Telephone = entreprise.Telephone,
            BanqueBIC = entreprise.BanqueBIC,
            BanqueNom = entreprise.BanqueNom,
            BanqueRIB = entreprise.BanqueRIB,
            BanqueTitulaire = entreprise.BanqueTitulaire,
            BanqueSwift = entreprise.BanqueSwift,
            MobileMoney = entreprise.MobileMoney,
            DocumentEntete = entreprise.DocumentEntete,
            DocumentPied = entreprise.DocumentPied,
            SlugUnique = entreprise.SlugUnique,
            Email = entreprise.Email ?? "contact@" + entreprise.SlugUnique + ".com",
            PaysNom = entreprise.Pays?.Nom ?? "",
            DeviseBase = entreprise.DeviseBase, // Ou entreprise.Devise (CFA)
            TauxTVA = entreprise.TauxTVA, // 18.0m Taux standard UEMOA par défaut
            PlanComptableCode = "SYSCOHADA",
        };

        return Ok(model);
    }

    [HttpPut("profil")]
    public async Task<IActionResult> UpdateProfil([FromBody] EntrepriseUpdateRequest request)
    {
        var tenantId = _tenantContext.TenantId;
        if (tenantId == null) return Unauthorized();

        var entreprise = await _db.Tenants
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Id == tenantId);

        if (entreprise == null) return NotFound();

        // Mise à jour des champs
        // Mise à jour des champs (nom obligatoire, 2 à 150 caractères)
        try { entreprise.Nom = Finama.Core.Validation.ValidationContact.Nom(request.Nom, "Nom de l'entreprise"); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        entreprise.Adresse = request.Adresse;
        entreprise.Telephone = request.Telephone;
        entreprise.NumeroFiscal = request.NumeroFiscal;
        entreprise.TauxTVA = request.TauxTVA;

        // Coordonnées de paiement (imprimées sur les factures et les devis)
        try
        {
            entreprise.BanqueNom = Texte(request.BanqueNom, 150, 1, "Banque");
            entreprise.BanqueTitulaire = Texte(request.BanqueTitulaire, 150, 1, "Titulaire du compte");
            entreprise.BanqueBIC = Texte(request.BanqueBIC, 60, 1, "RIB / numéro de compte");
            entreprise.BanqueSwift = Texte(request.BanqueSwift, 20, 1, "Code SWIFT / BIC")?.ToUpperInvariant();
            entreprise.MobileMoney = Texte(request.MobileMoney, 300, 6, "Numéros Mobile Money");

            // En-tête et pied de page des factures et devis : abonnés payants (sinon, inchangés)
            if (await _db.EstPayantAsync(User))
            {
                entreprise.DocumentEntete = Texte(request.DocumentEntete, 300, 6, "En-tête des documents");
                entreprise.DocumentPied = Texte(request.DocumentPied, 300, 6, "Pied de page des documents");
            }
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }

        await _db.SaveChangesAsync();

        return Ok(new { message = "Informations mises à jour avec succès." });
    }

    /// <summary>Texte facultatif : espaces retirés, longueur et nombre de lignes limités (null si vide).</summary>
    private static string? Texte(string? valeur, int max, int lignesMax, string champ)
    {
        if (string.IsNullOrWhiteSpace(valeur)) return null;
        var lignes = valeur.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var texte = string.Join("\n", lignes);
        if (texte.Length > max) throw new ArgumentException($"{champ} : {max} caractères au maximum.");
        if (lignes.Count > lignesMax) throw new ArgumentException($"{champ} : {lignesMax} ligne(s) au maximum.");
        return texte;
    }
}