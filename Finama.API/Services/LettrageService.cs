using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>
/// Lettrage des comptes de tiers (40, 41...) : on rapproche les lignes qui se compensent (facture ↔ règlement)
/// sous un même code (A, B, ... Z, AA...). Balance âgée : ce qui reste dû, par ancienneté depuis l'échéance.
/// </summary>
public interface ILettrageService
{
    Task<List<CompteLettrableDto>> ComptesAsync(Guid exerciceId, CancellationToken ct = default);
    Task<List<LigneLettrageDto>> LignesAsync(Guid exerciceId, Guid compteId, bool inclureLettrees, CancellationToken ct = default);
    Task<ResultatLettrageDto> LettrerAsync(List<Guid> ligneIds, CancellationToken ct = default);
    Task<ResultatLettrageDto> DelettrerAsync(Guid compteId, string code, CancellationToken ct = default);
    Task<ResultatLettrageDto> LettrageAutomatiqueAsync(Guid exerciceId, Guid compteId, CancellationToken ct = default);
    Task<BalanceAgeeDto> BalanceAgeeAsync(Guid exerciceId, bool fournisseurs, DateTime dateReference, CancellationToken ct = default);
}

public class LettrageService : ILettrageService
{
    private static readonly string[] PrefixesTiers = ["40", "41", "42", "43", "44", "45", "46", "47"];
    private readonly AppDbContext _db;

    public LettrageService(AppDbContext db) => _db = db;

    private IQueryable<LigneEcriture> Lignes(Guid exerciceId) => _db.LignesEcriture.AsNoTracking()
        .Where(l => l.Ecriture.ExerciceId == exerciceId && l.Ecriture.Statut == StatutEcriture.Validee);

    public async Task<List<CompteLettrableDto>> ComptesAsync(Guid exerciceId, CancellationToken ct = default)
    {
        var lignes = await Lignes(exerciceId)
            .Where(l => l.Compte.Numero.StartsWith("40") || l.Compte.Numero.StartsWith("41") || l.Compte.Numero.StartsWith("42")
                     || l.Compte.Numero.StartsWith("46") || l.Compte.Numero.StartsWith("47"))
            .GroupBy(l => new { l.CompteId, l.Compte.Numero, l.Compte.Libelle })
            .Select(g => new
            {
                g.Key.CompteId, g.Key.Numero, g.Key.Libelle,
                Solde = g.Sum(x => x.Debit - x.Credit),
                NonLettrees = g.Count(x => x.Lettrage == null)
            })
            .ToListAsync(ct);
        return lignes.OrderBy(x => x.Numero)
            .Select(x => new CompteLettrableDto(x.CompteId, x.Numero, x.Libelle, x.Solde, x.NonLettrees)).ToList();
    }

    public async Task<List<LigneLettrageDto>> LignesAsync(Guid exerciceId, Guid compteId, bool inclureLettrees, CancellationToken ct = default)
    {
        var q = Lignes(exerciceId).Where(l => l.CompteId == compteId);
        if (!inclureLettrees) q = q.Where(l => l.Lettrage == null);
        return await q.OrderBy(l => l.Ecriture.DateEcriture).ThenBy(l => l.Ecriture.Reference)
            .Select(l => new LigneLettrageDto(l.Id, l.Ecriture.DateEcriture,
                l.Ecriture.Facture != null ? l.Ecriture.Facture.DateEcheance : null,
                l.Ecriture.Journal, l.Ecriture.Reference, l.Libelle ?? l.Ecriture.Libelle,
                l.Tiers != null ? l.Tiers.Nom : null, l.Debit, l.Credit, l.Lettrage))
            .ToListAsync(ct);
    }

    public async Task<ResultatLettrageDto> LettrerAsync(List<Guid> ligneIds, CancellationToken ct = default)
    {
        var ids = ligneIds.Distinct().ToList();
        if (ids.Count < 2) throw new InvalidOperationException("Sélectionnez au moins deux lignes à lettrer.");

        var lignes = await _db.LignesEcriture.Include(l => l.Ecriture)
            .Where(l => ids.Contains(l.Id)).ToListAsync(ct);
        if (lignes.Count != ids.Count) throw new KeyNotFoundException("Une ou plusieurs lignes sont introuvables.");
        if (lignes.Any(l => l.Ecriture.Statut != StatutEcriture.Validee)) throw new InvalidOperationException("Seules les écritures validées peuvent être lettrées.");
        if (lignes.Select(l => l.CompteId).Distinct().Count() > 1) throw new InvalidOperationException("Les lignes doivent toutes appartenir au même compte.");
        if (lignes.Any(l => l.Lettrage != null)) throw new InvalidOperationException("Une des lignes est déjà lettrée : délettrez-la d'abord.");

        var ecart = lignes.Sum(l => l.Debit - l.Credit);
        if (ecart != 0)
            throw new InvalidOperationException($"Les lignes ne s'équilibrent pas : écart de {Math.Abs(ecart):N0} ({(ecart > 0 ? "débit" : "crédit")} en trop).");

        var code = await ProchainCodeAsync(lignes[0].CompteId, ct);
        foreach (var l in lignes) { l.Lettrage = code; l.DateLettrage = DateTime.UtcNow; }
        await _db.SaveChangesAsync(ct);
        return new ResultatLettrageDto(1, lignes.Count, $"{lignes.Count} lignes lettrées « {code} ».");
    }

    public async Task<ResultatLettrageDto> DelettrerAsync(Guid compteId, string code, CancellationToken ct = default)
    {
        var lignes = await _db.LignesEcriture.Where(l => l.CompteId == compteId && l.Lettrage == code).ToListAsync(ct);
        if (lignes.Count == 0) throw new KeyNotFoundException($"Aucune ligne lettrée « {code} » sur ce compte.");
        foreach (var l in lignes) { l.Lettrage = null; l.DateLettrage = null; }
        await _db.SaveChangesAsync(ct);
        return new ResultatLettrageDto(1, lignes.Count, $"Lettrage « {code} » supprimé ({lignes.Count} lignes).");
    }

    /// <summary>
    /// Par tiers : (1) une facture et un règlement du même montant ; (2) si toutes les lignes d'un tiers se soldent, tout est lettré ensemble.
    /// </summary>
    public async Task<ResultatLettrageDto> LettrageAutomatiqueAsync(Guid exerciceId, Guid compteId, CancellationToken ct = default)
    {
        var lignes = await _db.LignesEcriture.Include(l => l.Ecriture)
            .Where(l => l.CompteId == compteId && l.Lettrage == null
                     && l.Ecriture.ExerciceId == exerciceId && l.Ecriture.Statut == StatutEcriture.Validee)
            .OrderBy(l => l.Ecriture.DateEcriture)
            .ToListAsync(ct);

        var prochain = await ProchainCodeAsync(compteId, ct);
        var nbLettrages = 0;
        var nbLignes = 0;
        void Lettrer(IEnumerable<LigneEcriture> groupe)
        {
            foreach (var l in groupe) { l.Lettrage = prochain; l.DateLettrage = DateTime.UtcNow; nbLignes++; }
            nbLettrages++;
            prochain = CodeSuivant(prochain);
        }

        foreach (var tiers in lignes.GroupBy(l => l.TiersId))
        {
            var restantes = tiers.ToList();
            // 1. Paires de montants égaux, dans l'ordre chronologique
            foreach (var debit in restantes.Where(l => l.Debit > 0).ToList())
            {
                var credit = restantes.FirstOrDefault(c => c.Lettrage == null && c.Credit == debit.Debit && c.Debit == 0);
                if (credit is null || debit.Lettrage != null) continue;
                Lettrer([debit, credit]);
            }
            // 2. Reste d'un tiers entièrement soldé
            var reste = restantes.Where(l => l.Lettrage == null).ToList();
            if (reste.Count >= 2 && reste.Sum(l => l.Debit - l.Credit) == 0) Lettrer(reste);
        }

        await _db.SaveChangesAsync(ct);
        return new ResultatLettrageDto(nbLettrages, nbLignes, nbLettrages == 0
            ? "Aucune correspondance évidente : lettrez à la main les lignes qui se compensent."
            : $"{nbLettrages} lettrage(s) automatique(s), {nbLignes} lignes rapprochées.");
    }

    private async Task<string> ProchainCodeAsync(Guid compteId, CancellationToken ct)
    {
        var codes = await _db.LignesEcriture.Where(l => l.CompteId == compteId && l.Lettrage != null)
            .Select(l => l.Lettrage!).Distinct().ToListAsync(ct);
        var max = codes.OrderBy(c => c.Length).ThenBy(c => c, StringComparer.Ordinal).LastOrDefault();
        return max is null ? "A" : CodeSuivant(max);
    }

    /// <summary>A → B ... Z → AA → AB ... ZZ → AAA.</summary>
    public static string CodeSuivant(string code)
    {
        var c = code.ToCharArray();
        for (var i = c.Length - 1; i >= 0; i--)
        {
            if (c[i] < 'Z') { c[i]++; return new string(c); }
            c[i] = 'A';
        }
        return "A" + new string(c);
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Balance âgée
    // ═════════════════════════════════════════════════════════════════════════

    public async Task<BalanceAgeeDto> BalanceAgeeAsync(Guid exerciceId, bool fournisseurs, DateTime dateReference, CancellationToken ct = default)
    {
        var prefixe = fournisseurs ? "40" : "41";
        var lignes = await Lignes(exerciceId)
            .Where(l => l.Compte.Numero.StartsWith(prefixe) && l.Lettrage == null && l.Ecriture.DateEcriture <= dateReference)
            .Select(l => new
            {
                l.TiersId, TiersNom = l.Tiers != null ? l.Tiers.Nom : null,
                l.CompteId, Compte = l.Compte.Numero, CompteLibelle = l.Compte.Libelle,
                Date = l.Ecriture.DateEcriture,
                Echeance = l.Ecriture.Facture != null ? l.Ecriture.Facture.DateEcheance : null,
                // Montant dû vu du tiers : débit pour un client, crédit pour un fournisseur
                Montant = fournisseurs ? l.Credit - l.Debit : l.Debit - l.Credit
            })
            .ToListAsync(ct);

        var resultat = new List<LigneBalanceAgeeDto>();
        foreach (var g in lignes.GroupBy(l => (Cle: l.TiersId ?? l.CompteId, l.TiersId != null)))
        {
            var premier = g.First();
            var nom = premier.TiersNom ?? premier.CompteLibelle;

            // Les règlements non lettrés soldent d'abord les dettes les plus anciennes
            var dus = g.Where(x => x.Montant > 0).OrderBy(x => x.Echeance ?? x.Date)
                       .Select(x => (Echeance: (x.Echeance ?? x.Date).Date, Reste: x.Montant)).ToList();
            var aImputer = -g.Where(x => x.Montant < 0).Sum(x => x.Montant);
            for (var i = 0; i < dus.Count && aImputer > 0; i++)
            {
                var impute = Math.Min(dus[i].Reste, aImputer);
                dus[i] = (dus[i].Echeance, dus[i].Reste - impute);
                aImputer -= impute;
            }

            decimal nonEchu = 0, b30 = 0, b60 = 0, b90 = 0, plus = 0;
            foreach (var (echeance, reste) in dus.Where(d => d.Reste > 0))
            {
                var retard = (dateReference.Date - echeance).Days;
                if (retard <= 0) nonEchu += reste;
                else if (retard <= 30) b30 += reste;
                else if (retard <= 60) b60 += reste;
                else if (retard <= 90) b90 += reste;
                else plus += reste;
            }
            nonEchu -= aImputer;   // avance non imputée : montant négatif (le tiers a trop payé)
            var total = nonEchu + b30 + b60 + b90 + plus;
            if (total == 0) continue;
            resultat.Add(new LigneBalanceAgeeDto(nom, premier.Compte, nonEchu, b30, b60, b90, plus, total,
                dus.Where(d => d.Reste > 0).Select(d => (DateTime?)d.Echeance).Min()));
        }

        resultat = resultat.OrderByDescending(r => r.Plus90 + r.De61a90).ThenByDescending(r => r.Total).ToList();
        var totalGeneral = new LigneBalanceAgeeDto("TOTAL", "", resultat.Sum(r => r.NonEchu), resultat.Sum(r => r.De1a30),
            resultat.Sum(r => r.De31a60), resultat.Sum(r => r.De61a90), resultat.Sum(r => r.Plus90), resultat.Sum(r => r.Total), null);
        return new BalanceAgeeDto(fournisseurs ? "fournisseurs" : "clients", dateReference.Date, resultat, totalGeneral);
    }
}
