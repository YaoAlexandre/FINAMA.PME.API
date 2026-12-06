using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>
/// Registre des immobilisations : plan d'amortissement (linéaire au prorata des jours, base 360, ou dégressif fiscal),
/// passage des dotations annuelles en comptabilité (une OD par exercice) et cession.
/// </summary>
public interface IImmobilisationsService
{
    Task<List<ImmobilisationDto>> ListerAsync(int annee, CancellationToken ct = default);
    Task<List<LignePlanAmortissementDto>> PlanAsync(Guid id, CancellationToken ct = default);
    Task<Guid> CreerAsync(ImmobilisationRequest r, CancellationToken ct = default);
    Task ModifierAsync(Guid id, ImmobilisationRequest r, CancellationToken ct = default);
    Task SupprimerAsync(Guid id, CancellationToken ct = default);
    Task<ResultatDotationsDto> PasserDotationsAsync(Guid exerciceId, Guid utilisateurId, CancellationToken ct = default);
    Task<string> CederAsync(Guid id, CessionImmobilisationRequest r, Guid utilisateurId, CancellationToken ct = default);
}

public class ImmobilisationsService : IImmobilisationsService
{
    private readonly AppDbContext _db;
    private readonly IEcritureService _ecritures;
    private readonly ITenantContext _tenant;

    public ImmobilisationsService(AppDbContext db, IEcritureService ecritures, ITenantContext tenant)
    {
        _db = db;
        _ecritures = ecritures;
        _tenant = tenant;
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Plan d'amortissement
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>Coefficient fiscal du dégressif selon la durée (3-4 ans : 1,5 ; 5-6 ans : 2 ; au-delà : 2,5).</summary>
    public static decimal CoefficientDegressif(int duree) => duree <= 4 ? 1.5m : duree <= 6 ? 2m : 2.5m;

    /// <summary>Dotation et cumul par année. S'arrête à l'amortissement complet ou à la cession.</summary>
    public static IReadOnlyList<(int Annee, decimal Dotation, decimal Cumul)> Plan(Immobilisation i)
    {
        var plan = new List<(int, decimal, decimal)>();
        var valeur = i.ValeurAcquisition;
        if (valeur <= 0 || i.DureeAnnees <= 0) return plan;

        var debut = i.DateMiseEnService.Date;
        var cession = i.DateCession?.Date;
        decimal cumul = 0;

        if (i.Mode == ModeAmortissement.Degressif && i.DureeAnnees >= 3)
        {
            // Dégressif : prorata en mois dès le mois de mise en service ; bascule en linéaire quand celui-ci devient plus fort
            var taux = CoefficientDegressif(i.DureeAnnees) / i.DureeAnnees;
            var moisRestants = i.DureeAnnees * 12m;
            for (var annee = debut.Year; cumul < valeur && annee <= debut.Year + i.DureeAnnees + 1; annee++)
            {
                if (cession is { } c0 && c0.Year < annee) break;
                var vnc = valeur - cumul;
                var mois = annee == debut.Year ? 13 - debut.Month : 12;
                if (cession is { } c && c.Year == annee) mois = Math.Max(0, c.Month - (annee == debut.Year ? debut.Month - 1 : 0));
                var degressif = vnc * taux * mois / 12m;
                var lineaire = moisRestants <= 0 ? vnc : vnc * Math.Min(1m, mois / moisRestants);
                var dot = Math.Min(vnc, Math.Round(Math.Max(degressif, lineaire), 0, MidpointRounding.AwayFromZero));
                cumul += dot;
                plan.Add((annee, dot, cumul));
                moisRestants -= mois;
            }
            return plan;
        }

        // Linéaire : prorata au jour près (base 360 jours, mois de 30 jours)
        var annuite = valeur / i.DureeAnnees;
        for (var annee = debut.Year; cumul < valeur && annee <= debut.Year + i.DureeAnnees + 1; annee++)
        {
            if (cession is { } c0 && c0.Year < annee) break;
            var du = annee == debut.Year ? debut : new DateTime(annee, 1, 1);
            var au = cession is { } c && c.Year == annee ? c : new DateTime(annee, 12, 31);
            var dot = Math.Min(valeur - cumul, Math.Round(annuite * Jours360(du, au) / 360m, 0, MidpointRounding.AwayFromZero));
            cumul += dot;
            plan.Add((annee, dot, cumul));
        }
        return plan;
    }

    /// <summary>Nombre de jours entre deux dates d'une même année, bornes incluses, en base 360 (mois de 30 jours).</summary>
    public static int Jours360(DateTime du, DateTime au)
    {
        static int J(DateTime d) => Math.Min(d.Day, 30);
        var finJour = au.Month == 12 && au.Day == 31 ? 30 : J(au);
        return Math.Clamp((au.Month - du.Month) * 30 + (finJour - J(du)) + 1, 0, 360);
    }

    public async Task<List<LignePlanAmortissementDto>> PlanAsync(Guid id, CancellationToken ct = default)
    {
        var i = await _db.Immobilisations.Include(x => x.Dotations).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Immobilisation introuvable.");
        var annees = await _db.Exercices.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.Annee, ct);
        var passees = i.Dotations.Where(d => !d.IsDeleted).Select(d => annees.GetValueOrDefault(d.ExerciceId)).ToHashSet();

        var taux = i.Mode == ModeAmortissement.Degressif && i.DureeAnnees >= 3
            ? CoefficientDegressif(i.DureeAnnees) / i.DureeAnnees : 1m / i.DureeAnnees;
        return Plan(i).Select(p => new LignePlanAmortissementDto(p.Annee, i.ValeurAcquisition, Math.Round(taux * 100, 2),
            p.Dotation, p.Cumul, i.ValeurAcquisition - p.Cumul, passees.Contains(p.Annee))).ToList();
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Registre
    // ═════════════════════════════════════════════════════════════════════════

    public async Task<List<ImmobilisationDto>> ListerAsync(int annee, CancellationToken ct = default)
    {
        var immos = await _db.Immobilisations.Include(x => x.Dotations).AsNoTracking().OrderBy(x => x.Code).ToListAsync(ct);
        var comptes = await _db.CompteComptables.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Numero, ct);
        var exercice = await _db.Exercices.AsNoTracking().FirstOrDefaultAsync(e => e.Annee == annee, ct);

        return immos.Select(i =>
        {
            var plan = Plan(i);
            var dotation = plan.Where(p => p.Annee == annee).Sum(p => p.Dotation);
            var cumul = plan.Where(p => p.Annee <= annee).Select(p => p.Cumul).DefaultIfEmpty(0).Max();
            var etat = i.DateCession is { } dc && dc.Year <= annee ? "Cédé"
                     : i.DateMiseEnService.Year > annee ? "Pas encore en service"
                     : cumul >= i.ValeurAcquisition ? "Totalement amorti" : "En service";
            var passee = exercice is not null && i.Dotations.Any(d => !d.IsDeleted && d.ExerciceId == exercice.Id);
            return new ImmobilisationDto(i.Id, i.Code, i.Libelle,
                comptes.GetValueOrDefault(i.CompteImmobilisationId, "?"), comptes.GetValueOrDefault(i.CompteAmortissementId, "?"),
                comptes.GetValueOrDefault(i.CompteDotationId, "?"), i.CompteImmobilisationId, i.CompteAmortissementId, i.CompteDotationId,
                i.DateAcquisition, i.DateMiseEnService, i.ValeurAcquisition, i.DureeAnnees, (int)i.Mode, i.DateCession, i.PrixCession, i.Notes,
                dotation, cumul, i.ValeurAcquisition - cumul, etat, passee);
        }).ToList();
    }

    public async Task<Guid> CreerAsync(ImmobilisationRequest r, CancellationToken ct = default)
    {
        var i = new Immobilisation { TenantId = _tenant.TenantId ?? throw new UnauthorizedAccessException("Entreprise non identifiée.") };
        await RemplirAsync(i, r, ct);
        i.Code = string.IsNullOrWhiteSpace(r.Code) ? await ProchainCodeAsync(ct) : r.Code.Trim();
        if (await _db.Immobilisations.AnyAsync(x => x.Code == i.Code, ct))
            throw new InvalidOperationException($"Le code « {i.Code} » est déjà utilisé.");
        _db.Immobilisations.Add(i);
        await _db.SaveChangesAsync(ct);
        return i.Id;
    }

    public async Task ModifierAsync(Guid id, ImmobilisationRequest r, CancellationToken ct = default)
    {
        var i = await _db.Immobilisations.Include(x => x.Dotations).FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Immobilisation introuvable.");
        if (i.Dotations.Any(d => !d.IsDeleted)
            && (r.ValeurAcquisition != i.ValeurAcquisition || r.DureeAnnees != i.DureeAnnees || r.Mode != (int)i.Mode
                || (r.DateMiseEnService ?? r.DateAcquisition).Date != i.DateMiseEnService.Date || r.CompteImmobilisationId != i.CompteImmobilisationId))
            throw new InvalidOperationException("Des dotations ont déjà été passées : la valeur, la durée, le mode, le compte et la date de mise en service ne peuvent plus changer.");
        await RemplirAsync(i, r, ct);
        if (!string.IsNullOrWhiteSpace(r.Code) && r.Code.Trim() != i.Code)
        {
            if (await _db.Immobilisations.AnyAsync(x => x.Id != id && x.Code == r.Code.Trim(), ct))
                throw new InvalidOperationException($"Le code « {r.Code.Trim()} » est déjà utilisé.");
            i.Code = r.Code.Trim();
        }
        i.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    public async Task SupprimerAsync(Guid id, CancellationToken ct = default)
    {
        var i = await _db.Immobilisations.Include(x => x.Dotations).FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Immobilisation introuvable.");
        if (i.Dotations.Any(d => !d.IsDeleted))
            throw new InvalidOperationException("Des dotations ont déjà été comptabilisées pour ce bien : enregistrez plutôt sa cession ou sa mise au rebut.");
        i.IsDeleted = true;
        await _db.SaveChangesAsync(ct);
    }

    private async Task RemplirAsync(Immobilisation i, ImmobilisationRequest r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Libelle)) throw new InvalidOperationException("Indiquez la désignation du bien.");
        if (r.ValeurAcquisition <= 0) throw new InvalidOperationException("La valeur d'acquisition doit être positive.");
        if (r.DureeAnnees is < 1 or > 50) throw new InvalidOperationException("La durée d'amortissement doit être comprise entre 1 et 50 ans.");
        if (r.Mode is not (0 or 1)) throw new InvalidOperationException("Mode d'amortissement inconnu.");
        if (r.Mode == 1 && r.DureeAnnees < 3) throw new InvalidOperationException("Le dégressif n'est possible qu'à partir de 3 ans : choisissez le linéaire.");
        var service = (r.DateMiseEnService ?? r.DateAcquisition).Date;
        if (service < r.DateAcquisition.Date) throw new InvalidOperationException("La mise en service ne peut pas précéder l'acquisition.");

        var compte = await _db.CompteComptables.AsNoTracking().FirstOrDefaultAsync(c => c.Id == r.CompteImmobilisationId, ct)
            ?? throw new KeyNotFoundException("Compte d'immobilisation introuvable.");
        if (!new[] { "21", "22", "23", "24" }.Any(compte.Numero.StartsWith))
            throw new InvalidOperationException("Choisissez un compte d'immobilisation amortissable (21 à 24).");

        // 244 → 2844 → 284 → 28 ; 21 → 6812, 22-24 → 6813 → 681
        var racine = compte.Numero[1..Math.Min(4, compte.Numero.Length)];
        i.CompteAmortissementId = r.CompteAmortissementId
            ?? await CompteAsync(ct, "28" + racine, "28" + racine[..Math.Min(2, racine.Length)], "28" + racine[..1], "28")
            ?? throw new InvalidOperationException("Aucun compte d'amortissement (28) dans le plan comptable : créez-le d'abord.");
        i.CompteDotationId = r.CompteDotationId
            ?? await CompteAsync(ct, compte.Numero.StartsWith("21") ? "6812" : "6813", "681")
            ?? throw new InvalidOperationException("Aucun compte de dotation aux amortissements (681) dans le plan comptable.");

        i.Libelle = r.Libelle.Trim();
        i.CompteImmobilisationId = compte.Id;
        i.DateAcquisition = r.DateAcquisition.Date;
        i.DateMiseEnService = service;
        i.ValeurAcquisition = r.ValeurAcquisition;
        i.DureeAnnees = r.DureeAnnees;
        i.Mode = (ModeAmortissement)r.Mode;
        i.Notes = string.IsNullOrWhiteSpace(r.Notes) ? null : r.Notes.Trim();
    }

    /// <summary>Premier compte actif du plan qui commence par l'un des préfixes (le plus court d'abord).</summary>
    private async Task<Guid?> CompteAsync(CancellationToken ct, params string[] prefixes)
    {
        foreach (var p in prefixes.Distinct())
        {
            var id = await _db.CompteComptables.AsNoTracking()
                .Where(c => c.EstActif && c.Numero.StartsWith(p))
                .OrderBy(c => c.Numero.Length).ThenBy(c => c.Numero)
                .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
            if (id is not null) return id;
        }
        return null;
    }

    private async Task<string> ProchainCodeAsync(CancellationToken ct)
    {
        var n = await _db.Immobilisations.IgnoreQueryFilters().CountAsync(x => x.TenantId == _tenant.TenantId, ct) + 1;
        string code;
        do code = $"IMMO-{n++:D4}"; while (await _db.Immobilisations.AnyAsync(x => x.Code == code, ct));
        return code;
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Comptabilisation
    // ═════════════════════════════════════════════════════════════════════════

    public async Task<ResultatDotationsDto> PasserDotationsAsync(Guid exerciceId, Guid utilisateurId, CancellationToken ct = default)
    {
        var exercice = await _db.Exercices.AsNoTracking().FirstOrDefaultAsync(e => e.Id == exerciceId, ct)
            ?? throw new KeyNotFoundException("Exercice introuvable.");
        if (exercice.EstCloture) throw new InvalidOperationException("L'exercice est clôturé.");

        var immos = await _db.Immobilisations.Include(x => x.Dotations).ToListAsync(ct);
        var aPasser = immos
            .Where(i => !i.Dotations.Any(d => !d.IsDeleted && d.ExerciceId == exerciceId))
            .Select(i => (Immo: i, Montant: Plan(i).Where(p => p.Annee == exercice.Annee).Sum(p => p.Dotation)))
            .Where(x => x.Montant > 0)
            .ToList();

        if (aPasser.Count == 0)
            return new ResultatDotationsDto(0, 0, null, $"Rien à passer : les dotations {exercice.Annee} sont déjà comptabilisées ou aucun bien n'est à amortir.");

        // Une paire de lignes par couple de comptes : débit dotation, crédit amortissement
        var lignes = new List<CreerLigneEcritureRequest>();
        foreach (var g in aPasser.GroupBy(x => (x.Immo.CompteDotationId, x.Immo.CompteAmortissementId)))
        {
            var total = g.Sum(x => x.Montant);
            var libelle = g.Count() == 1 ? $"Dotation {exercice.Annee} — {g.First().Immo.Libelle}" : $"Dotations {exercice.Annee} ({g.Count()} biens)";
            lignes.Add(new CreerLigneEcritureRequest(g.Key.CompteDotationId, null, libelle, total, 0));
            lignes.Add(new CreerLigneEcritureRequest(g.Key.CompteAmortissementId, null, libelle, 0, total));
        }

        var ecriture = await _ecritures.CreerAsync(new CreerEcritureRequest(exercice.DateFin, $"Dotations aux amortissements {exercice.Annee}",
            "OD", exercice.Id, null, lignes), utilisateurId);
        await _ecritures.ValiderAsync(ecriture.Id, utilisateurId);

        foreach (var (immo, montant) in aPasser)
            _db.DotationsImmobilisation.Add(new DotationImmobilisation
            {
                TenantId = immo.TenantId, ImmobilisationId = immo.Id, ExerciceId = exercice.Id, Montant = montant, EcritureId = ecriture.Id
            });
        await _db.SaveChangesAsync(ct);

        var totalGeneral = aPasser.Sum(x => x.Montant);
        return new ResultatDotationsDto(aPasser.Count, totalGeneral, ecriture.Reference,
            $"Écriture {ecriture.Reference} passée : {aPasser.Count} bien(s), {totalGeneral:N0} de dotations {exercice.Annee}.");
    }

    public async Task<string> CederAsync(Guid id, CessionImmobilisationRequest r, Guid utilisateurId, CancellationToken ct = default)
    {
        var i = await _db.Immobilisations.Include(x => x.Dotations).FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Immobilisation introuvable.");
        if (i.DateCession is not null) throw new InvalidOperationException("Ce bien est déjà sorti du patrimoine.");
        if (r.DateCession.Date < i.DateMiseEnService) throw new InvalidOperationException("La cession ne peut pas précéder la mise en service.");
        if (r.PrixCession < 0) throw new InvalidOperationException("Le prix de cession ne peut pas être négatif.");

        var exercice = await _db.Exercices.AsNoTracking()
            .FirstOrDefaultAsync(e => !e.EstCloture && e.DateDebut <= r.DateCession.Date && e.DateFin >= r.DateCession.Date, ct)
            ?? throw new InvalidOperationException("Aucun exercice ouvert ne couvre la date de cession.");
        if (i.Dotations.Any(d => !d.IsDeleted && d.ExerciceId == exercice.Id))
            throw new InvalidOperationException($"La dotation {exercice.Annee} complète est déjà passée pour ce bien : la cession doit être saisie avant la dotation de fin d'année.");

        // Cumul réellement comptabilisé (dotations passées les années précédentes) + dotation complémentaire jusqu'à la cession
        i.DateCession = r.DateCession.Date;
        i.PrixCession = r.PrixCession;
        var plan = Plan(i);
        var dotationCession = plan.Where(p => p.Annee == exercice.Annee).Sum(p => p.Dotation);
        var cumul = plan.Select(p => p.Cumul).DefaultIfEmpty(0).Max();
        var vnc = i.ValeurAcquisition - cumul;
        var resultat = r.PrixCession - vnc;

        var message = $"Cession enregistrée : valeur nette {vnc:N0}, prix {r.PrixCession:N0}, {(resultat >= 0 ? "plus" : "moins")}-value de {Math.Abs(resultat):N0}.";
        if (r.Comptabiliser)
        {
            var compteVnc = await CompteAsync(ct, "812", "81") ?? throw new InvalidOperationException("Compte 812 (valeur comptable des cessions) absent du plan.");
            var compteProduit = await CompteAsync(ct, "822", "82") ?? throw new InvalidOperationException("Compte 822 (produits des cessions) absent du plan.");
            var compteCreance = await CompteAsync(ct, "485") ?? throw new InvalidOperationException("Compte 485 (créances sur cessions) absent du plan.");

            var lignes = new List<CreerLigneEcritureRequest>();
            if (dotationCession > 0)
            {
                lignes.Add(new(i.CompteDotationId, null, $"Dotation jusqu'à la cession — {i.Libelle}", dotationCession, 0));
                lignes.Add(new(i.CompteAmortissementId, null, $"Dotation jusqu'à la cession — {i.Libelle}", 0, dotationCession));
            }
            if (cumul > 0) lignes.Add(new(i.CompteAmortissementId, null, $"Sortie des amortissements — {i.Libelle}", cumul, 0));
            if (vnc > 0) lignes.Add(new(compteVnc, null, $"Valeur nette comptable cédée — {i.Libelle}", vnc, 0));
            lignes.Add(new(i.CompteImmobilisationId, null, $"Sortie du bien — {i.Libelle}", 0, i.ValeurAcquisition));
            if (r.PrixCession > 0)
            {
                lignes.Add(new(compteCreance, null, $"Prix de cession — {i.Libelle}", r.PrixCession, 0));
                lignes.Add(new(compteProduit, null, $"Prix de cession — {i.Libelle}", 0, r.PrixCession));
            }

            var e = await _ecritures.CreerAsync(new CreerEcritureRequest(r.DateCession.Date, $"Cession — {i.Libelle}", "OD", exercice.Id, null, lignes), utilisateurId);
            await _ecritures.ValiderAsync(e.Id, utilisateurId);
            if (dotationCession > 0)
                _db.DotationsImmobilisation.Add(new DotationImmobilisation
                { TenantId = i.TenantId, ImmobilisationId = i.Id, ExerciceId = exercice.Id, Montant = dotationCession, EcritureId = e.Id });
            message += $" Écriture {e.Reference} passée.";
        }

        await _db.SaveChangesAsync(ct);
        return message;
    }
}
