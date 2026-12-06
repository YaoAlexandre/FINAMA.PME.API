using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>
/// Déclaration de TVA d'une période : TVA collectée (443) − TVA déductible (445) − crédit antérieur (4449)
/// = TVA à payer ou crédit à reporter. La liquidation passe l'OD qui solde ces comptes vers 4441 (TVA due) ou 4449 (crédit).
/// </summary>
public interface ITvaService
{
    Task<DeclarationTvaDto> DeclarationAsync(DateTime du, DateTime au, CancellationToken ct = default);
    Task<DeclarationTvaDto> LiquiderAsync(DateTime du, DateTime au, Guid utilisateurId, CancellationToken ct = default);
}

public class TvaService : ITvaService
{
    public const string PrefixeLiquidation = "Liquidation TVA";
    private readonly AppDbContext _db;
    private readonly IEcritureService _ecritures;

    public TvaService(AppDbContext db, IEcritureService ecritures)
    {
        _db = db;
        _ecritures = ecritures;
    }

    private static string LibelleLiquidation(DateTime du, DateTime au) => $"{PrefixeLiquidation} du {du:dd/MM/yyyy} au {au:dd/MM/yyyy}";

    private sealed record Solde(Guid CompteId, string Numero, string Libelle, decimal Debit, decimal Credit);

    /// <summary>Mouvements de la période par compte, hors reports à nouveau, clôtures et liquidations de TVA.</summary>
    private async Task<List<Solde>> MouvementsAsync(DateTime du, DateTime au, CancellationToken ct)
        => await _db.LignesEcriture.AsNoTracking()
            .Where(l => l.Ecriture.Statut == StatutEcriture.Validee
                     && l.Ecriture.DateEcriture >= du.Date && l.Ecriture.DateEcriture <= au.Date
                     && l.Ecriture.Journal != "RAN"
                     && !l.Ecriture.Reference.StartsWith("CLOT-")
                     && !l.Ecriture.Libelle.StartsWith(PrefixeLiquidation)
                     && (l.Compte.Numero.StartsWith("443") || l.Compte.Numero.StartsWith("445") || l.Compte.Numero.StartsWith("70")))
            .GroupBy(l => new { l.CompteId, l.Compte.Numero, l.Compte.Libelle })
            .Select(g => new Solde(g.Key.CompteId, g.Key.Numero, g.Key.Libelle, g.Sum(x => x.Debit), g.Sum(x => x.Credit)))
            .ToListAsync(ct);

    /// <summary>Crédit de TVA (4449, solde débiteur) au jour qui précède la période.</summary>
    private async Task<decimal> CreditAnterieurAsync(DateTime du, CancellationToken ct)
    {
        var exercice = await _db.Exercices.AsNoTracking()
            .Where(e => e.DateDebut <= du.Date && e.DateFin >= du.Date).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (exercice is null) return 0;
        var solde = await _db.LignesEcriture.AsNoTracking()
            .Where(l => l.Ecriture.ExerciceId == exercice && l.Ecriture.Statut == StatutEcriture.Validee
                     && l.Ecriture.DateEcriture < du.Date && l.Compte.Numero.StartsWith("4449"))
            .SumAsync(l => l.Debit - l.Credit, ct);
        return Math.Max(0, solde);
    }

    public async Task<DeclarationTvaDto> DeclarationAsync(DateTime du, DateTime au, CancellationToken ct = default)
    {
        if (au.Date < du.Date) throw new InvalidOperationException("La fin de période précède son début.");
        if ((au.Date - du.Date).TotalDays > 366) throw new InvalidOperationException("Choisissez une période d'un an au plus.");

        var mvts = await MouvementsAsync(du, au, ct);
        var collectee = mvts.Where(m => m.Numero.StartsWith("443")).Select(m => new LigneTvaDto(m.Numero, m.Libelle, m.Credit - m.Debit))
                            .Where(l => l.Montant != 0).ToList();
        var deductible = mvts.Where(m => m.Numero.StartsWith("445")).Select(m => new LigneTvaDto(m.Numero, m.Libelle, m.Debit - m.Credit))
                             .Where(l => l.Montant != 0).ToList();
        var ca = mvts.Where(m => m.Numero.StartsWith("70")).Sum(m => m.Credit - m.Debit);
        var totalCollectee = collectee.Sum(l => l.Montant);
        var totalDeductible = deductible.Sum(l => l.Montant);
        var creditAnterieur = await CreditAnterieurAsync(du, ct);
        var nette = totalCollectee - totalDeductible - creditAnterieur;

        var libelle = LibelleLiquidation(du, au);
        var liquidation = await _db.Ecritures.AsNoTracking()
            .Where(e => e.Libelle == libelle && e.Statut != StatutEcriture.Brouillon).Select(e => e.Reference).FirstOrDefaultAsync(ct);

        var avertissements = new List<string>();
        var taux = await _db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.Id == _db.Exercices.Select(e => e.TenantId).FirstOrDefault()).Select(t => t.TauxTVA).FirstOrDefaultAsync(ct);
        if (ca > 0 && totalCollectee == 0)
            avertissements.Add("Des ventes sont enregistrées sans aucune TVA collectée : vérifiez qu'elles sont bien exonérées.");
        else if (ca > 0 && taux > 0)
        {
            var tauxApparent = totalCollectee / ca * 100;
            if (Math.Abs(tauxApparent - taux) > 1)
                avertissements.Add($"La TVA collectée représente {tauxApparent:0.0} % du chiffre d'affaires, pour un taux normal de {taux:0.##} % : " +
                                   "ventes exonérées, à taux réduit, ou TVA mal ventilée ?");
        }
        if (await _db.Ecritures.AnyAsync(e => e.Statut == StatutEcriture.Brouillon && e.DateEcriture >= du.Date && e.DateEcriture <= au.Date, ct))
            avertissements.Add("Des écritures de la période sont encore en brouillon : elles ne sont pas comptées.");

        return new DeclarationTvaDto(du.Date, au.Date, ca, totalCollectee, collectee, totalDeductible, deductible,
            creditAnterieur, nette, Math.Max(0, nette), Math.Max(0, -nette), liquidation, avertissements);
    }

    public async Task<DeclarationTvaDto> LiquiderAsync(DateTime du, DateTime au, Guid utilisateurId, CancellationToken ct = default)
    {
        var d = await DeclarationAsync(du, au, ct);
        if (d.LiquidationReference is not null)
            throw new InvalidOperationException($"Cette période est déjà liquidée (écriture {d.LiquidationReference}).");
        if (d.TvaCollectee == 0 && d.TvaDeductible == 0)
            throw new InvalidOperationException("Aucune TVA sur la période : rien à liquider.");

        var exercice = await _db.Exercices.AsNoTracking()
            .FirstOrDefaultAsync(e => e.DateDebut <= au.Date && e.DateFin >= au.Date, ct)
            ?? throw new InvalidOperationException("Aucun exercice ne couvre la fin de la période.");
        if (exercice.EstCloture) throw new InvalidOperationException("L'exercice est clôturé.");

        var comptes = await _db.CompteComptables.AsNoTracking().Where(c => c.EstActif).Select(c => new { c.Id, c.Numero }).ToListAsync(ct);
        Guid Compte(string numero) => comptes.First(c => c.Numero == numero).Id;
        Guid? Racine(string prefixe) => comptes.Where(c => c.Numero.StartsWith(prefixe)).OrderBy(c => c.Numero.Length).ThenBy(c => c.Numero)
                                               .Select(c => (Guid?)c.Id).FirstOrDefault();

        var libelle = LibelleLiquidation(du, au);
        var lignes = new List<CreerLigneEcritureRequest>();
        foreach (var c in d.DetailCollectee)
            lignes.Add(c.Montant > 0 ? new(Compte(c.Compte), null, libelle, c.Montant, 0) : new(Compte(c.Compte), null, libelle, 0, -c.Montant));
        foreach (var c in d.DetailDeductible)
            lignes.Add(c.Montant > 0 ? new(Compte(c.Compte), null, libelle, 0, c.Montant) : new(Compte(c.Compte), null, libelle, -c.Montant, 0));

        var credit = Racine("4449") ?? throw new InvalidOperationException("Compte 4449 (crédit de TVA à reporter) absent du plan comptable.");
        if (d.CreditAnterieur > 0) lignes.Add(new(credit, null, $"{libelle} — crédit antérieur imputé", 0, d.CreditAnterieur));
        if (d.TvaAPayer > 0)
        {
            var due = Racine("4441") ?? throw new InvalidOperationException("Compte 4441 (État, TVA due) absent du plan comptable.");
            lignes.Add(new(due, null, $"{libelle} — TVA à payer", 0, d.TvaAPayer));
        }
        if (d.CreditAReporter > 0) lignes.Add(new(credit, null, $"{libelle} — crédit à reporter", d.CreditAReporter, 0));

        var e = await _ecritures.CreerAsync(new CreerEcritureRequest(au.Date, libelle, "OD", exercice.Id, null, lignes), utilisateurId);
        await _ecritures.ValiderAsync(e.Id, utilisateurId);
        return await DeclarationAsync(du, au, ct);
    }
}
