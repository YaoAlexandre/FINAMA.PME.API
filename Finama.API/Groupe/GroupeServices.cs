using Finama.API.Exports;
using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Groupe;

// ═════════════════════════════════════════════════════════════════════════════
// DTO
// ═════════════════════════════════════════════════════════════════════════════

public record StructureCourteDto(Guid TenantId, string Nom, string Devise, string Pays, bool EstCourante);

public record MoisChiffresDto(string Mois, decimal Ventes, decimal Marge, decimal Depenses);
public record TopArticleDto(string Libelle, decimal Quantite, decimal Montant);
public record CategorieMontantDto(string Categorie, decimal Montant);
public record StatStructureDto(Guid TenantId, string Nom, string Devise, List<MoisChiffresDto> Mois,
    List<TopArticleDto> TopArticles, List<CategorieMontantDto> DepensesParCategorie);
public record StatistiquesGroupeDto(List<string> Mois, List<StatStructureDto> Structures);

public record AccesStructureDto(Guid TenantId, Guid UtilisateurId, string Role, bool EstActif);
public record PersonneAccesDto(string Nom, string Email, bool EstMoi, Guid UnUtilisateurId, List<AccesStructureDto> Acces);
public record AccesGroupeDto(List<StructureCourteDto> Structures, List<PersonneAccesDto> Personnes);
public record DonnerAccesGroupeRequest(Guid UtilisateurId, Guid TenantId, string Role);

public record CategorieApercuDto(string Categorie, int NbACopier, int NbDejaPresents);
public record ApercuCopieDto(string Source, int NbArticles, int NbACopier, int NbDejaPresents, List<CategorieApercuDto> Categories);
public record CopierArticlesRequest(Guid SourceTenantId, List<string>? Categories, bool AvecPhotos);
public record ResultatCopieDto(int Copies, int DejaPresents, int CategoriesCreees);

public record LigneMontantDto(string Ref, string Libelle, decimal Montant, bool EstSolde);
public record SectionBilanDto(string Section, List<LigneMontantDto> Lignes, decimal Total);
public record StructureBilanDto(string Nom, bool Incluse, string? Raison, decimal? ChiffreAffaires, decimal? Resultat, bool? ExerciceCloture);
public record BilanCombineDto(int Annee, string Devise, List<int> Annees, List<string> Devises, List<StructureBilanDto> Structures,
    List<SectionBilanDto> Actif, decimal TotalActif, List<SectionBilanDto> Passif, decimal TotalPassif, List<LigneMontantDto> CompteResultat);

// ═════════════════════════════════════════════════════════════════════════════
// Service
// ═════════════════════════════════════════════════════════════════════════════

/// <summary>
/// Fonctions « plusieurs structures » du gérant : statistiques comparées, accès des personnes,
/// copie d'articles et bilan combiné. Lecture hors filtre multi-entreprises limitée aux structures qu'il gère.
/// </summary>
public class GroupeService
{
    private readonly AppDbContext _app;
    private readonly ICommerceDbContext _commerce;
    private readonly IAuthService _auth;
    private readonly ILogger<GroupeService> _log;

    public GroupeService(AppDbContext app, ICommerceDbContext commerce, IAuthService auth, ILogger<GroupeService> log)
    {
        _app = app;
        _commerce = commerce;
        _auth = auth;
        _log = log;
    }

    // ─── Statistiques comparées (12 derniers mois) ───────────────────────────

    public async Task<StatistiquesGroupeDto> StatistiquesAsync(Guid userId, CancellationToken ct)
    {
        var structures = await GroupeCommun.StructuresGereesAsync(_app, userId, ct);
        var maintenant = DateTime.UtcNow;
        var debut = new DateTime(maintenant.Year, maintenant.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-11);
        var mois = Enumerable.Range(0, 12).Select(i => debut.AddMonths(i)).ToList();
        static string M(int a, int m) => $"{a:0000}-{m:00}";

        var resultat = new List<StatStructureDto>();
        foreach (var s in structures)
        {
            var ventes = _commerce.Ventes.IgnoreQueryFilters()
                .Where(v => v.TenantId == s.TenantId && v.Statut == StatutVente.Validee && v.DateVente >= debut);

            var parMois = (await ventes.GroupBy(v => new { v.DateVente.Year, v.DateVente.Month })
                    .Select(g => new { g.Key.Year, g.Key.Month, Total = g.Sum(v => v.TotalTTC) }).ToListAsync(ct))
                .ToDictionary(x => M(x.Year, x.Month), x => x.Total);

            var lignes = from l in _commerce.VenteLignes.IgnoreQueryFilters()
                         join v in ventes on l.VenteId equals v.Id
                         where l.TenantId == s.TenantId
                         select new { l, v.DateVente };

            var margeParMois = (await lignes.GroupBy(x => new { x.DateVente.Year, x.DateVente.Month })
                    .Select(g => new { g.Key.Year, g.Key.Month, Marge = g.Sum(x => x.l.MontantHT - x.l.CoutUnitaire * x.l.Quantite) })
                    .ToListAsync(ct))
                .ToDictionary(x => M(x.Year, x.Month), x => x.Marge);

            var top = await lignes.GroupBy(x => x.l.ProduitId)
                .Select(g => new { Libelle = g.Max(x => x.l.Libelle), Quantite = g.Sum(x => x.l.Quantite), Montant = g.Sum(x => x.l.MontantTTC) })
                .OrderByDescending(x => x.Montant).Take(5).ToListAsync(ct);

            var paiements = _app.PaiementsDepense.IgnoreQueryFilters()
                .Where(p => p.TenantId == s.TenantId && !p.IsDeleted && p.DatePaiement >= debut);

            var depParMois = (await paiements.GroupBy(p => new { p.DatePaiement.Year, p.DatePaiement.Month })
                    .Select(g => new { g.Key.Year, g.Key.Month, Total = g.Sum(p => p.Montant) }).ToListAsync(ct))
                .ToDictionary(x => M(x.Year, x.Month), x => x.Total);

            var depParCategorie = await paiements
                .GroupBy(p => p.Depense!.Categorie ?? "")
                .Select(g => new { Categorie = g.Key, Total = g.Sum(p => p.Montant) })
                .OrderByDescending(x => x.Total).Take(8).ToListAsync(ct);

            resultat.Add(new StatStructureDto(s.TenantId, s.Nom, s.Devise,
                mois.Select(m =>
                {
                    var k = M(m.Year, m.Month);
                    return new MoisChiffresDto(k, parMois.GetValueOrDefault(k), margeParMois.GetValueOrDefault(k), depParMois.GetValueOrDefault(k));
                }).ToList(),
                top.Select(t => new TopArticleDto(t.Libelle, t.Quantite, t.Montant)).ToList(),
                depParCategorie.Select(d => new CategorieMontantDto(string.IsNullOrWhiteSpace(d.Categorie) ? "Sans catégorie" : d.Categorie, d.Total)).ToList()));
        }
        return new StatistiquesGroupeDto(mois.Select(m => M(m.Year, m.Month)).ToList(), resultat);
    }

    // ─── Accès : qui a accès à quelle structure ──────────────────────────────

    public async Task<AccesGroupeDto> AccesAsync(Guid userId, Guid? tenantCourant, CancellationToken ct)
    {
        var structures = await GroupeCommun.StructuresGereesAsync(_app, userId, ct);
        var ids = structures.Select(s => s.TenantId).ToList();
        var monEmail = (await _app.Utilisateurs.IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => u.Email).FirstAsync(ct)).ToLower();

        var lignes = await _app.Utilisateurs.IgnoreQueryFilters()
            .Where(u => u.TenantId != null && ids.Contains(u.TenantId.Value) && !u.IsDeleted
                        && u.Role != RoleUtilisateur.SuperAdmin && u.Role != RoleUtilisateur.Support)
            .Select(u => new { u.Id, u.TenantId, u.Nom, u.Prenom, u.Email, u.Role, u.EstActif, u.CreatedAt })
            .ToListAsync(ct);

        // Une personne = un e-mail (unique dans chaque structure, commun à ses comptes reliés)
        var personnes = lignes
            .GroupBy(u => u.Email.ToLower())
            .Select(g =>
            {
                var premier = g.OrderBy(u => u.CreatedAt).First();
                return new PersonneAccesDto($"{premier.Prenom} {premier.Nom}".Trim(), premier.Email, g.Key == monEmail, premier.Id,
                    g.Select(u => new AccesStructureDto(u.TenantId!.Value, u.Id, u.Role.ToString(), u.EstActif)).ToList());
            })
            .OrderByDescending(p => p.EstMoi).ThenBy(p => p.Nom)
            .ToList();

        return new AccesGroupeDto(structures.Select(s => new StructureCourteDto(s.TenantId, s.Nom, s.Devise, s.Pays, s.TenantId == tenantCourant)).ToList(), personnes);
    }

    public Task DonnerAccesAsync(Guid userId, DonnerAccesGroupeRequest r)
        => _auth.DonnerAccesStructureAsync(userId, new DonnerAccesStructureRequest(r.UtilisateurId, r.Role), r.TenantId);

    /// <summary>
    /// Retire l'accès d'une personne à une structure : son compte dans cette structure est supprimé (réactivable en lui redonnant l'accès).
    /// Interdit sur soi-même et sur le dernier administrateur de la structure.
    /// </summary>
    public async Task RetirerAccesAsync(Guid userId, Guid utilisateurCibleId, CancellationToken ct)
    {
        var cible = await _app.Utilisateurs.IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == utilisateurCibleId && !u.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Accès introuvable.");
        var structure = await GroupeCommun.ExigerGerantAsync(_app, userId, cible.TenantId ?? Guid.Empty, ct);

        var monEmail = await _app.Utilisateurs.IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => u.Email).FirstAsync(ct);
        if (string.Equals(monEmail, cible.Email, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Vous ne pouvez pas retirer votre propre accès.");

        if (cible.Role == RoleUtilisateur.AdminTenant && cible.EstActif)
        {
            var autresAdmins = await _app.Utilisateurs.IgnoreQueryFilters().CountAsync(u =>
                u.TenantId == cible.TenantId && u.Id != cible.Id && !u.IsDeleted && u.EstActif && u.Role == RoleUtilisateur.AdminTenant, ct);
            if (autresAdmins == 0)
                throw new InvalidOperationException($"{cible.Prenom} est le seul administrateur de « {structure.Nom} » : accès non retirable.");
        }

        cible.IsDeleted = true;
        cible.EstActif = false;
        cible.RefreshToken = null;
        cible.RefreshTokenExpireAt = null;
        cible.OtpCode = null;
        cible.OtpExpireAt = null;
        _app.AppareilsConfiance.RemoveRange(await _app.AppareilsConfiance.IgnoreQueryFilters().Where(a => a.UtilisateurId == cible.Id).ToListAsync(ct));
        await _app.SaveChangesAsync(ct);
        _log.LogInformation("Accès de {Cible} à l'entreprise {Tenant} retiré par {Admin}.", cible.Id, cible.TenantId, userId);
    }

    // ─── Copie d'articles vers la structure ouverte ──────────────────────────

    private async Task<(StructureGeree Source, Guid Cible)> VerifierCopieAsync(Guid userId, Guid sourceId, Guid? tenantCourant, CancellationToken ct)
    {
        if (tenantCourant is not { } cible) throw new UnauthorizedAccessException("Aucune structure ouverte.");
        await GroupeCommun.ExigerGerantAsync(_app, userId, cible, ct);
        var source = await GroupeCommun.ExigerGerantAsync(_app, userId, sourceId, ct);
        if (sourceId == cible) throw new InvalidOperationException("Choisissez une autre structure que celle ouverte.");
        return (source, cible);
    }

    private static string CheminCategorie(Guid? id, IReadOnlyDictionary<Guid, Categorie> cats)
    {
        var noms = new List<string>();
        for (var i = 0; id is { } c && cats.TryGetValue(c, out var cat) && i < 10; i++) { noms.Insert(0, cat.Libelle); id = cat.ParentId; }
        return noms.Count == 0 ? "Sans catégorie" : string.Join(" › ", noms);
    }

    public async Task<ApercuCopieDto> ApercuCopieAsync(Guid userId, Guid sourceId, Guid? tenantCourant, CancellationToken ct)
    {
        var (source, cible) = await VerifierCopieAsync(userId, sourceId, tenantCourant, ct);
        var produits = await _commerce.Produits.IgnoreQueryFilters().AsNoTracking().Include(p => p.CodesBarres)
            .Where(p => p.TenantId == source.TenantId && p.EstActif).ToListAsync(ct);
        var cats = await _commerce.Categories.IgnoreQueryFilters().AsNoTracking().Where(c => c.TenantId == source.TenantId).ToDictionaryAsync(c => c.Id, ct);

        var copieur = new CopieurCatalogue(_commerce, cible);
        await copieur.ChargerAsync(ct);
        var lignes = produits.Select(p => new { Cat = CheminCategorie(p.CategorieId, cats), Present = copieur.Correspondant(p.Reference, p.Libelle, p.CodesBarres.Select(c => c.Code)) is not null }).ToList();

        return new ApercuCopieDto(source.Nom, lignes.Count, lignes.Count(l => !l.Present), lignes.Count(l => l.Present),
            lignes.GroupBy(l => l.Cat).OrderBy(g => g.Key)
                .Select(g => new CategorieApercuDto(g.Key, g.Count(l => !l.Present), g.Count(l => l.Present))).ToList());
    }

    public async Task<ResultatCopieDto> CopierArticlesAsync(Guid userId, CopierArticlesRequest r, Guid? tenantCourant, CancellationToken ct)
    {
        var (source, cible) = await VerifierCopieAsync(userId, r.SourceTenantId, tenantCourant, ct);
        var produits = await _commerce.Produits.IgnoreQueryFilters().AsNoTracking()
            .Include(p => p.CodesBarres).Include(p => p.Livre!).ThenInclude(l => l.Editeur)
            .Where(p => p.TenantId == source.TenantId && p.EstActif).ToListAsync(ct);
        var cats = await _commerce.Categories.IgnoreQueryFilters().AsNoTracking().Where(c => c.TenantId == source.TenantId).ToDictionaryAsync(c => c.Id, ct);
        var choix = r.Categories is { Count: > 0 } ? r.Categories.ToHashSet() : null;

        var copieur = new CopieurCatalogue(_commerce, cible);
        await copieur.ChargerAsync(ct);
        var nbCategoriesAvant = await _commerce.Categories.CountAsync(ct);

        // 1. Articles absents de la structure ouverte (un article en double dans la source n'est copié qu'une fois)
        var aCopier = new List<Produit>();
        var deja = 0;
        var vus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in produits.Where(p => choix is null || choix.Contains(CheminCategorie(p.CategorieId, cats))))
        {
            if (copieur.Correspondant(p.Reference, p.Libelle, p.CodesBarres.Select(c => c.Code)) is not null || !vus.Add(p.Reference)) { deja++; continue; }
            aCopier.Add(p);
        }

        // 2. Photos des seuls articles copiés, en un chargement
        var ids = aCopier.Select(p => p.Id).ToList();
        var images = r.AvecPhotos && ids.Count > 0
            ? (await _commerce.ImagesProduits.IgnoreQueryFilters().AsNoTracking()
                .Where(i => i.TenantId == source.TenantId && ids.Contains(i.ProduitId)).ToListAsync(ct)).ToLookup(i => i.ProduitId)
            : null;

        foreach (var p in aCopier) copieur.Copier(p, cats, images?[p.Id] ?? []);

        await _commerce.SaveChangesAsync(ct);
        var nbCategoriesApres = await _commerce.Categories.CountAsync(ct);
        _log.LogInformation("{Nb} articles copiés de {Source} vers {Cible} par {User}.", aCopier.Count, source.TenantId, cible, userId);
        return new ResultatCopieDto(aCopier.Count, deja, nbCategoriesApres - nbCategoriesAvant);
    }

    // ─── Bilan et compte de résultat combinés ────────────────────────────────

    private const string JournalReportANouveau = "RAN";
    private const string PrefixeClotureGestion = "CLOT-GES-";

    private sealed record Cumul(string Numero, string Libelle, int Classe, int Categorie, decimal Debit, decimal Credit);

    private async Task<List<Cumul>> CumulsAsync(Guid tenantId, Guid exerciceId, CancellationToken ct)
        => await _app.LignesEcriture.IgnoreQueryFilters().AsNoTracking()
            .Where(l => !l.IsDeleted && !l.Ecriture.IsDeleted && l.Ecriture.TenantId == tenantId
                        && l.Ecriture.ExerciceId == exerciceId && l.Ecriture.Statut == StatutEcriture.Validee)
            .GroupBy(l => new
            {
                l.Compte.Numero, l.Compte.Libelle, l.Compte.Classe,
                Categorie = l.Ecriture.Journal == JournalReportANouveau ? 1 : l.Ecriture.Reference.StartsWith(PrefixeClotureGestion) ? 2 : 0
            })
            .Select(g => new Cumul(g.Key.Numero, g.Key.Libelle, (int)g.Key.Classe, g.Key.Categorie, g.Sum(x => x.Debit), g.Sum(x => x.Credit)))
            .ToListAsync(ct);

    /// <summary>Balance par numéro de compte (les comptes de même numéro des différentes structures sont additionnés).</summary>
    private static List<LigneBalanceDto> Balance(IEnumerable<Cumul> cumuls) => cumuls
        .GroupBy(c => c.Numero)
        .Select(g =>
        {
            decimal d = g.Sum(x => x.Debit), c = g.Sum(x => x.Credit);
            return new LigneBalanceDto(Guid.Empty, g.Key, g.First().Libelle, g.First().Classe, 0, 0, d, c, Math.Max(0, d - c), Math.Max(0, c - d));
        })
        .OrderBy(l => l.Numero)
        .ToList();

    private static List<LigneBalanceDto> Additionner(IEnumerable<LigneBalanceDto> lignes) => lignes
        .GroupBy(l => l.Numero)
        .Select(g => new LigneBalanceDto(Guid.Empty, g.Key, g.First().Libelle, g.First().Classe, 0, 0,
            g.Sum(x => x.MouvementsDebit), g.Sum(x => x.MouvementsCredit), g.Sum(x => x.SoldeFinalDebit), g.Sum(x => x.SoldeFinalCredit)))
        .OrderBy(l => l.Numero)
        .ToList();

    public async Task<BilanCombineDto> BilanCombineAsync(Guid userId, int? annee, string? devise, CancellationToken ct)
    {
        var structures = await GroupeCommun.StructuresGereesAsync(_app, userId, ct);
        var devises = structures.Select(s => s.Devise).Distinct().OrderBy(d => d).ToList();
        var dev = devise is not null && devises.Contains(devise) ? devise
            : structures.GroupBy(s => s.Devise).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";
        var ids = structures.Select(s => s.TenantId).ToList();

        var exercices = await _app.Exercices.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.TenantId != null && ids.Contains(e.TenantId.Value) && !e.IsDeleted)
            .Select(e => new { e.Id, TenantId = e.TenantId!.Value, e.Annee, e.EstCloture })
            .ToListAsync(ct);
        var annees = exercices.Select(e => e.Annee).Distinct().OrderByDescending(a => a).ToList();
        var an = annee is { } a && annees.Contains(a) ? a : annees.FirstOrDefault(x => x <= DateTime.UtcNow.Year, annees.FirstOrDefault());

        // Soldes calculés structure par structure puis additionnés : un découvert d'une structure
        // ne doit pas s'annuler avec la trésorerie d'une autre.
        var clotures = new List<LigneBalanceDto>();
        var gestions = new List<LigneBalanceDto>();
        var lignesStructures = new List<StructureBilanDto>();
        foreach (var s in structures)
        {
            if (s.Devise != dev) { lignesStructures.Add(new(s.Nom, false, $"Autre devise ({s.Devise})", null, null, null)); continue; }
            var ex = exercices.FirstOrDefault(e => e.TenantId == s.TenantId && e.Annee == an);
            if (ex is null) { lignesStructures.Add(new(s.Nom, false, $"Pas d'exercice {an}", null, null, null)); continue; }

            var cumuls = await CumulsAsync(s.TenantId, ex.Id, ct);
            if (cumuls.Count == 0) { lignesStructures.Add(new(s.Nom, false, "Aucune écriture validée", null, null, ex.EstCloture)); continue; }
            var gestionStructure = Balance(cumuls.Where(c => c.Categorie != 2));
            clotures.AddRange(Balance(cumuls));
            gestions.AddRange(gestionStructure);
            var cr = EtatsFinanciersSyscohada.CompteDeResultat(gestionStructure);
            lignesStructures.Add(new(s.Nom, true, null, cr.FirstOrDefault(l => l.Ref == "XB")?.Montant, cr.FirstOrDefault(l => l.Ref == "XI")?.Montant, ex.EstCloture));
        }

        var cloture = Additionner(clotures);
        var gestion = Additionner(gestions);

        var actif = EtatsFinanciersSyscohada.Actif(cloture)
            .Select(sec => new SectionBilanDto(sec.Section, sec.Lignes.Select(l => new LigneMontantDto(l.Ref, l.Libelle, l.Net, false)).ToList(), sec.Lignes.Sum(l => l.Net)))
            .ToList();
        var passif = EtatsFinanciersSyscohada.Passif(cloture)
            .Select(sec => new SectionBilanDto(sec.Section, sec.Lignes.Select(l => new LigneMontantDto(l.Ref, l.Libelle, l.Montant, false)).ToList(), sec.Lignes.Sum(l => l.Montant)))
            .ToList();
        var compteResultat = EtatsFinanciersSyscohada.CompteDeResultat(gestion)
            .Select(l => new LigneMontantDto(l.Ref, l.Libelle, l.Montant, l.EstSolde)).ToList();

        return new BilanCombineDto(an, dev, annees, devises, lignesStructures,
            actif, actif.Sum(s => s.Total), passif, passif.Sum(s => s.Total), compteResultat);
    }
}
