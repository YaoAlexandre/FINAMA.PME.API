using System.Security.Claims;
using Finama.Commerce.Core.Domain;
using Finama.Commerce.Core.DTOs;
using Finama.Core.Entities;
using Finama.Commerce.Application.Common;
using Finama.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Groupe;

/// <summary>Chiffres d'une structure, vus depuis la vue d'ensemble du groupe.</summary>
public record StructureGroupeDto(
    Guid TenantId, string Nom, string Pays, string Devise, bool EstCourante, bool EstActive, string Plan, DateTime? AbonnementExpireAt,
    decimal CaJour, int NbVentesJour, decimal CaMois, int NbVentesMois, decimal CaMoisPrecedent, decimal MargeMois,
    decimal DepensesPayeesMois, decimal DepensesAPayer, int DepensesAValider,
    decimal? Tresorerie, decimal Creances, int ArticlesSousSeuil);

/// <summary>Totaux par devise (on n'additionne jamais des F CFA et des francs guinéens).</summary>
public record TotalGroupeDto(
    string Devise, int NbStructures, decimal CaJour, int NbVentesJour, decimal CaMois, decimal CaMoisPrecedent, decimal MargeMois,
    decimal DepensesPayeesMois, decimal DepensesAPayer, decimal? Tresorerie, decimal Creances);

public record TableauBordGroupeDto(DateTime CalculeLe, List<StructureGroupeDto> Structures, List<TotalGroupeDto> Totaux);

/// <summary>
/// Vue d'ensemble de toutes les structures dont l'utilisateur est administrateur (comptes reliés par CompteId).
/// Lecture seule : les filtres multi-entreprises sont levés uniquement pour la liste de structures vérifiée ici.
/// </summary>
public class TableauBordGroupeService
{
    private readonly AppDbContext _app;
    private readonly ICommerceDbContext _commerce;

    public TableauBordGroupeService(AppDbContext app, ICommerceDbContext commerce)
    {
        _app = app;
        _commerce = commerce;
    }

    public async Task<TableauBordGroupeDto> ObtenirAsync(Guid utilisateurId, Guid? tenantCourant, CancellationToken ct)
    {
        var ids = (await GroupeCommun.StructuresGereesAsync(_app, utilisateurId, ct)).Select(s => s.TenantId).ToList();
        var maintenant = DateTime.UtcNow;
        var debutJour = maintenant.Date;                       // Afrique de l'Ouest et du Centre : UTC+0/+1, coupure à minuit UTC
        var debutMois = new DateTime(maintenant.Year, maintenant.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var debutMoisPrec = debutMois.AddMonths(-1);
        // Mois précédent comparé à la même date (du 1er au même jour) pour une évolution juste en cours de mois
        var finMoisPrecComparable = debutMoisPrec.AddDays(Math.Min(maintenant.Day, DateTime.DaysInMonth(debutMoisPrec.Year, debutMoisPrec.Month)));

        var tenants = await _app.Tenants.IgnoreQueryFilters()
            .Include(t => t.Pays)
            .Where(t => ids.Contains(t.Id) && !t.IsDeleted)
            .OrderBy(t => t.Nom)
            .ToListAsync(ct);

        var structures = new List<StructureGroupeDto>();
        foreach (var t in tenants)
        {
            var ventes = _commerce.Ventes.IgnoreQueryFilters()
                .Where(v => v.TenantId == t.Id && v.Statut == StatutVente.Validee);

            var jour = await ventes.Where(v => v.DateVente >= debutJour)
                .GroupBy(_ => 1).Select(g => new { Ca = g.Sum(v => v.TotalTTC), Nb = g.Count() }).FirstOrDefaultAsync(ct);
            var mois = await ventes.Where(v => v.DateVente >= debutMois)
                .GroupBy(_ => 1).Select(g => new { Ca = g.Sum(v => v.TotalTTC), Nb = g.Count() }).FirstOrDefaultAsync(ct);
            var caPrec = await ventes.Where(v => v.DateVente >= debutMoisPrec && v.DateVente < finMoisPrecComparable)
                .SumAsync(v => (decimal?)v.TotalTTC, ct) ?? 0;

            var idsVentesMois = ventes.Where(v => v.DateVente >= debutMois).Select(v => v.Id);
            var marge = await _commerce.VenteLignes.IgnoreQueryFilters()
                .Where(l => l.TenantId == t.Id && idsVentesMois.Contains(l.VenteId))
                .SumAsync(l => (decimal?)(l.MontantHT - l.CoutUnitaire * l.Quantite), ct) ?? 0;

            var creances = await _commerce.Clients.IgnoreQueryFilters()
                .Where(c => c.TenantId == t.Id && c.EstActif && (c.SoldeCredit > 0 || c.SoldeLivreur > 0))
                .SumAsync(c => (decimal?)(c.SoldeCredit + c.SoldeLivreur), ct) ?? 0;

            var sousSeuil = await _commerce.Produits.IgnoreQueryFilters().CountAsync(p =>
                p.TenantId == t.Id && p.EstActif && p.Type != TypeProduit.Service && p.SeuilReappro > 0 &&
                (_commerce.StocksProduits.IgnoreQueryFilters().Where(s => s.TenantId == t.Id && s.ProduitId == p.Id)
                    .Sum(s => (decimal?)s.Quantite) ?? 0) <= p.SeuilReappro, ct);

            var depensesPayees = await _app.PaiementsDepense.IgnoreQueryFilters()
                .Where(p => p.TenantId == t.Id && !p.IsDeleted && p.DatePaiement >= debutMois)
                .SumAsync(p => (decimal?)p.Montant, ct) ?? 0;

            var depenses = _app.Depenses.IgnoreQueryFilters().Where(d => d.TenantId == t.Id && !d.IsDeleted);
            var aPayer = await depenses
                .Where(d => d.Statut == StatutDepense.APayer || d.Statut == StatutDepense.PartiellementPayee)
                .SumAsync(d => (decimal?)((d.MontantAutorise ?? d.MontantEstime) - d.MontantPaye), ct) ?? 0;
            var aValider = await depenses.CountAsync(d => d.Statut == StatutDepense.AValider, ct);

            var tresorerie = await TresorerieAsync(t.Id, maintenant, ct);

            var active = t.EstActif && t.Actif && (t.AbonnementExpireAt is null || t.AbonnementExpireAt > maintenant);

            structures.Add(new StructureGroupeDto(
                t.Id, t.Nom, t.Pays?.Nom ?? "", t.DeviseBase, t.Id == tenantCourant, active, t.Plan.ToString(), t.AbonnementExpireAt,
                jour?.Ca ?? 0, jour?.Nb ?? 0, mois?.Ca ?? 0, mois?.Nb ?? 0, caPrec, marge,
                depensesPayees, Math.Max(0, aPayer), aValider,
                tresorerie, creances, sousSeuil));
        }

        var totaux = structures
            .GroupBy(s => s.Devise)
            .Select(g => new TotalGroupeDto(
                g.Key, g.Count(), g.Sum(s => s.CaJour), g.Sum(s => s.NbVentesJour), g.Sum(s => s.CaMois), g.Sum(s => s.CaMoisPrecedent),
                g.Sum(s => s.MargeMois), g.Sum(s => s.DepensesPayeesMois), g.Sum(s => s.DepensesAPayer),
                g.Any(s => s.Tresorerie is not null) ? g.Sum(s => s.Tresorerie ?? 0) : null,
                g.Sum(s => s.Creances)))
            .OrderByDescending(x => x.NbStructures)
            .ToList();

        return new TableauBordGroupeDto(maintenant, structures, totaux);
    }

    /// <summary>
    /// Trésorerie comptable : solde des comptes de classe 5 (caisse, banque, Mobile Money) de l'exercice en cours.
    /// Null si la structure n'a pas d'exercice ou ne tient pas sa comptabilité dans Finama.
    /// </summary>
    private async Task<decimal?> TresorerieAsync(Guid tenantId, DateTime maintenant, CancellationToken ct)
    {
        var exercices = _app.Exercices.IgnoreQueryFilters().Where(e => e.TenantId == tenantId && !e.IsDeleted);
        var exerciceId = await exercices
                .Where(e => e.DateDebut <= maintenant && e.DateFin >= maintenant)
                .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct)
            ?? await exercices.OrderByDescending(e => e.DateDebut).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (exerciceId is null) return null;

        var lignes = _app.LignesEcriture.IgnoreQueryFilters()
            .Where(l => !l.IsDeleted && l.Ecriture.TenantId == tenantId && l.Ecriture.ExerciceId == exerciceId
                        && !l.Ecriture.IsDeleted && l.Ecriture.Statut == StatutEcriture.Validee
                        && l.Compte.Classe == ClasseCompte.Classe5);
        if (!await lignes.AnyAsync(ct)) return null;
        return await lignes.SumAsync(l => l.Debit - l.Credit, ct);
    }
}

