using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>
/// Rapprochement bancaire : on pointe les lignes du compte de banque qui figurent sur le relevé.
/// Solde du relevé attendu = solde comptable − encaissements non pointés + décaissements non pointés.
/// Un rapprochement validé fige ses lignes ; il reste un brouillon modifiable par compte.
/// </summary>
public interface IRapprochementService
{
    Task<List<CompteLettrableDto>> ComptesAsync(CancellationToken ct = default);
    Task<EtatRapprochementDto> EtatAsync(Guid compteId, DateTime dateReleve, CancellationToken ct = default);
    Task<EtatRapprochementDto> EnregistrerAsync(EnregistrerRapprochementRequest r, CancellationToken ct = default);
    Task AnnulerAsync(Guid rapprochementId, CancellationToken ct = default);
}

public class RapprochementService : IRapprochementService
{
    private const string JournalReportANouveau = "RAN";
    private readonly AppDbContext _db;

    public RapprochementService(AppDbContext db) => _db = db;

    public async Task<List<CompteLettrableDto>> ComptesAsync(CancellationToken ct = default)
    {
        var comptes = await _db.LignesEcriture.AsNoTracking()
            .Where(l => l.Ecriture.Statut == StatutEcriture.Validee && l.Ecriture.Journal != JournalReportANouveau
                     && (l.Compte.Numero.StartsWith("52") || l.Compte.Numero.StartsWith("53") || l.Compte.Numero.StartsWith("55")))
            .GroupBy(l => new { l.CompteId, l.Compte.Numero, l.Compte.Libelle })
            .Select(g => new { g.Key.CompteId, g.Key.Numero, g.Key.Libelle, NonPointees = g.Count(x => x.RapprochementId == null) })
            .ToListAsync(ct);

        var result = new List<CompteLettrableDto>();
        foreach (var c in comptes.OrderBy(c => c.Numero))
            result.Add(new CompteLettrableDto(c.CompteId, c.Numero, c.Libelle, await SoldeAsync(c.CompteId, DateTime.Today, ct), c.NonPointees));
        return result;
    }

    /// <summary>Solde du compte à une date : écritures validées de l'exercice qui la contient (report à nouveau compris).</summary>
    private async Task<decimal> SoldeAsync(Guid compteId, DateTime date, CancellationToken ct)
    {
        var exercice = await _db.Exercices.AsNoTracking()
            .Where(e => e.DateDebut <= date.Date && e.DateFin >= date.Date).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct)
            ?? await _db.Exercices.AsNoTracking().Where(e => e.DateFin < date.Date).OrderByDescending(e => e.DateFin).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (exercice is null) return 0;
        return await _db.LignesEcriture.AsNoTracking()
            .Where(l => l.CompteId == compteId && l.Ecriture.ExerciceId == exercice && l.Ecriture.Statut == StatutEcriture.Validee
                     && l.Ecriture.DateEcriture <= date.Date)
            .SumAsync(l => l.Debit - l.Credit, ct);
    }

    /// <summary>
    /// Lignes pointables : écritures validées jusqu'à la date du relevé, hors reports à nouveau
    /// (sauf le report d'ouverture d'un dossier repris sans exercice précédent dans Finama), non pointées sur un relevé validé.
    /// </summary>
    private async Task<List<LigneEcriture>> CandidatesAsync(Guid compteId, DateTime dateReleve, Guid? brouillonId, CancellationToken ct)
    {
        var premierExercice = await _db.Exercices.AsNoTracking().OrderBy(e => e.Annee).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        return await _db.LignesEcriture.Include(l => l.Ecriture)
            .Where(l => l.CompteId == compteId && l.Ecriture.Statut == StatutEcriture.Validee && l.Ecriture.DateEcriture <= dateReleve.Date
                     && (l.Ecriture.Journal != JournalReportANouveau || l.Ecriture.ExerciceId == premierExercice)
                     && (l.RapprochementId == null || l.RapprochementId == brouillonId))
            .OrderBy(l => l.Ecriture.DateEcriture).ThenBy(l => l.Ecriture.Reference)
            .ToListAsync(ct);
    }

    public async Task<EtatRapprochementDto> EtatAsync(Guid compteId, DateTime dateReleve, CancellationToken ct = default)
    {
        var compte = await _db.CompteComptables.AsNoTracking().FirstOrDefaultAsync(c => c.Id == compteId, ct)
            ?? throw new KeyNotFoundException("Compte introuvable.");
        var brouillon = await _db.RapprochementsBancaires.AsNoTracking()
            .Where(r => r.CompteId == compteId && !r.EstValide).OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);

        var lignes = await CandidatesAsync(compteId, dateReleve, brouillon?.Id, ct);
        var soldeComptable = await SoldeAsync(compteId, dateReleve, ct);
        var nonPointees = lignes.Where(l => l.RapprochementId == null || l.RapprochementId != brouillon?.Id).ToList();
        var encaissements = nonPointees.Sum(l => l.Debit);
        var decaissements = nonPointees.Sum(l => l.Credit);
        var theorique = soldeComptable - encaissements + decaissements;
        var soldeReleve = brouillon?.SoldeReleve;

        var historique = await _db.RapprochementsBancaires.AsNoTracking()
            .Where(r => r.CompteId == compteId).OrderByDescending(r => r.DateReleve).Take(12)
            .Select(r => new RapprochementResumeDto(r.Id, r.DateReleve, r.SoldeReleve, r.SoldeComptable, r.EstValide,
                _db.LignesEcriture.Count(l => l.RapprochementId == r.Id)))
            .ToListAsync(ct);

        return new EtatRapprochementDto(compteId, $"{compte.Numero} {compte.Libelle}", dateReleve.Date, brouillon?.Id, soldeReleve,
            soldeComptable, encaissements, decaissements, theorique, soldeReleve is null ? null : soldeReleve - theorique,
            lignes.Select(l => new LigneRapprochementDto(l.Id, l.Ecriture.DateEcriture, l.Ecriture.Reference, l.Libelle ?? l.Ecriture.Libelle,
                l.Debit, l.Credit, brouillon is not null && l.RapprochementId == brouillon.Id)).ToList(),
            historique);
    }

    public async Task<EtatRapprochementDto> EnregistrerAsync(EnregistrerRapprochementRequest r, CancellationToken ct = default)
    {
        var compte = await _db.CompteComptables.AsNoTracking().FirstOrDefaultAsync(c => c.Id == r.CompteId, ct)
            ?? throw new KeyNotFoundException("Compte introuvable.");
        var dernierValide = await _db.RapprochementsBancaires.AsNoTracking()
            .Where(x => x.CompteId == r.CompteId && x.EstValide).OrderByDescending(x => x.DateReleve).FirstOrDefaultAsync(ct);
        if (dernierValide is not null && r.DateReleve.Date < dernierValide.DateReleve)
            throw new InvalidOperationException($"Un relevé au {dernierValide.DateReleve:dd/MM/yyyy} est déjà rapproché : choisissez une date postérieure.");

        var brouillon = await _db.RapprochementsBancaires
            .Where(x => x.CompteId == r.CompteId && !x.EstValide).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (brouillon is null)
        {
            brouillon = new RapprochementBancaire { CompteId = r.CompteId, TenantId = compte.TenantId };
            _db.RapprochementsBancaires.Add(brouillon);
        }
        brouillon.DateReleve = r.DateReleve.Date;
        brouillon.SoldeReleve = r.SoldeReleve;
        brouillon.Commentaire = string.IsNullOrWhiteSpace(r.Commentaire) ? null : r.Commentaire.Trim();
        await _db.SaveChangesAsync(ct);

        var candidates = await CandidatesAsync(r.CompteId, r.DateReleve, brouillon.Id, ct);
        var choisies = r.LignesPointees.ToHashSet();
        if (choisies.Except(candidates.Select(l => l.Id)).Any())
            throw new InvalidOperationException("Certaines lignes cochées ne peuvent pas être pointées sur ce relevé (date postérieure ou déjà rapprochées).");

        // Les lignes pointées d'un brouillon portent son identifiant ; décochées, elles redeviennent libres
        var attachees = await _db.LignesEcriture.Where(l => l.RapprochementId == brouillon.Id).ToListAsync(ct);
        foreach (var l in attachees.Where(l => !choisies.Contains(l.Id))) l.RapprochementId = null;
        foreach (var l in candidates.Where(l => choisies.Contains(l.Id))) l.RapprochementId = brouillon.Id;

        brouillon.SoldeComptable = await SoldeAsync(r.CompteId, r.DateReleve, ct);
        await _db.SaveChangesAsync(ct);

        var etat = await EtatAsync(r.CompteId, r.DateReleve, ct);
        if (r.Valider)
        {
            if (etat.Ecart != 0)
                throw new InvalidOperationException($"Écart de {Math.Abs(etat.Ecart ?? 0):N0} entre le relevé et la comptabilité : pointez les lignes manquantes ou saisissez les frais bancaires avant de valider.");
            brouillon.EstValide = true;
            brouillon.DateValidation = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            etat = await EtatAsync(r.CompteId, r.DateReleve, ct);
        }
        return etat;
    }

    /// <summary>Annule un rapprochement (le plus récent validé, ou le brouillon) : ses lignes redeviennent à pointer.</summary>
    public async Task AnnulerAsync(Guid rapprochementId, CancellationToken ct = default)
    {
        var rap = await _db.RapprochementsBancaires.FirstOrDefaultAsync(x => x.Id == rapprochementId, ct)
            ?? throw new KeyNotFoundException("Rapprochement introuvable.");
        if (rap.EstValide && await _db.RapprochementsBancaires.AnyAsync(x => x.CompteId == rap.CompteId && x.EstValide && x.DateReleve > rap.DateReleve, ct))
            throw new InvalidOperationException("Annulez d'abord les rapprochements plus récents de ce compte.");

        foreach (var l in await _db.LignesEcriture.Where(l => l.RapprochementId == rap.Id).ToListAsync(ct)) l.RapprochementId = null;
        rap.IsDeleted = true;
        await _db.SaveChangesAsync(ct);
    }
}
