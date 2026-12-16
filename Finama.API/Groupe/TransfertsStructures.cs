using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Groupe;

public record LigneTransfertRequest(Guid ProduitId, decimal Quantite);
public record EnvoyerTransfertRequest(Guid CibleTenantId, Guid MagasinSourceId, string? Note, List<LigneTransfertRequest> Lignes);
public record RecevoirTransfertRequest(Guid MagasinCibleId);

public record LigneTransfertDto(string Libelle, string Reference, decimal Quantite, decimal CoutUnitaire, string? NumeroLot, DateOnly? DatePeremption);
public record TransfertDto(Guid Id, string Numero, bool EstEnvoi, string SourceNom, string CibleNom, string MagasinSourceNom, string? MagasinCibleNom,
    string Statut, string? Note, DateTime DateEnvoi, string EnvoyeParNom, DateTime? DateReception, string? RecuParNom, decimal Valeur, List<LigneTransfertDto> Lignes);
public record MagasinCourtDto(Guid Id, string Nom, bool EstPrincipal);
public record ArticleTransfertDto(Guid Id, string Libelle, string Reference, decimal Stock, bool SuiviLots, bool AuPoids);

/// <summary>
/// Transfert de marchandises entre deux structures du même gérant, en deux temps :
///  1. la structure qui envoie (ouverte) sort le stock (lots en FEFO), au coût d'achat moyen ;
///  2. la structure qui reçoit (ouverte à son tour) choisit son magasin et fait l'entrée : article retrouvé
///     (référence, code-barres ou nom) ou créé par copie, lots et dates de péremption repris, coût moyen recalculé.
/// Tant qu'il n'est pas reçu, l'envoi peut être annulé : le stock revient dans la structure d'origine.
/// </summary>
public class TransfertsStructuresService
{
    private const string TypeDocument = "TRANSFERT_STRUCTURE";

    private readonly AppDbContext _app;
    private readonly ICommerceDbContext _db;
    private readonly ILogger<TransfertsStructuresService> _log;

    public TransfertsStructuresService(AppDbContext app, ICommerceDbContext db, ILogger<TransfertsStructuresService> log)
    {
        _app = app;
        _db = db;
        _log = log;
    }

    private static Guid Courant(Guid? tenant) => tenant ?? throw new UnauthorizedAccessException("Aucune structure ouverte.");

    // ─── Listes pour l'écran ─────────────────────────────────────────────────

    public Task<List<MagasinCourtDto>> MagasinsAsync(CancellationToken ct)
        => _db.Magasins.AsNoTracking().Where(m => m.EstActif)
            .OrderByDescending(m => m.EstPrincipal).ThenBy(m => m.Nom)
            .Select(m => new MagasinCourtDto(m.Id, m.Nom, m.EstPrincipal)).ToListAsync(ct);

    public async Task<List<ArticleTransfertDto>> ArticlesAsync(Guid magasinId, string? recherche, CancellationToken ct)
    {
        var q = _db.Produits.AsNoTracking().Where(p => p.EstActif && p.Type != TypeProduit.Service);
        if (!string.IsNullOrWhiteSpace(recherche))
        {
            var r = recherche.Trim().ToLower();
            q = q.Where(p => p.Libelle.ToLower().Contains(r) || p.Reference.ToLower().Contains(r) || p.CodesBarres.Any(c => c.Code.ToLower().Contains(r)));
        }
        return await q
            .Select(p => new { p.Id, p.Libelle, p.Reference, p.SuiviLots, p.Type,
                Stock = _db.StocksProduits.Where(s => s.ProduitId == p.Id && s.MagasinId == magasinId).Sum(s => (decimal?)s.Quantite) ?? 0 })
            .Where(a => a.Stock > 0)
            .OrderBy(a => a.Libelle).Take(30)
            .Select(a => new ArticleTransfertDto(a.Id, a.Libelle, a.Reference, a.Stock, a.SuiviLots, a.Type == TypeProduit.Vrac))
            .ToListAsync(ct);
    }

    public async Task<List<TransfertDto>> ListeAsync(Guid? tenantCourant, CancellationToken ct)
    {
        var t = Courant(tenantCourant);
        var liste = await _db.TransfertsStructures.AsNoTracking().Include(x => x.Lignes)
            .Where(x => x.SourceTenantId == t || x.CibleTenantId == t)
            .OrderByDescending(x => x.DateEnvoi).Take(100).ToListAsync(ct);
        return liste.Select(x => new TransfertDto(x.Id, x.Numero, x.SourceTenantId == t, x.SourceNom, x.CibleNom, x.MagasinSourceNom, x.MagasinCibleNom,
            x.Statut.ToString(), x.Note, x.DateEnvoi, x.EnvoyeParNom, x.DateReception, x.RecuParNom,
            Math.Round(x.Lignes.Sum(l => l.Quantite * l.CoutUnitaire), 2),
            x.Lignes.Select(l => new LigneTransfertDto(l.Libelle, l.Reference, l.Quantite, l.CoutUnitaire, l.NumeroLot, l.DatePeremption)).ToList())).ToList();
    }

    // ─── 1. Envoi (structure source ouverte) ─────────────────────────────────

    public async Task<TransfertDto> EnvoyerAsync(Guid userId, string userNom, Guid? tenantCourant, EnvoyerTransfertRequest r, CancellationToken ct)
    {
        var source = await GroupeCommun.ExigerGerantAsync(_app, userId, Courant(tenantCourant), ct);
        var cible = await GroupeCommun.ExigerGerantAsync(_app, userId, r.CibleTenantId, ct);
        if (cible.TenantId == source.TenantId) throw new BusinessRuleException("Choisissez une autre structure que celle qui envoie.");
        if (cible.Devise != source.Devise)
            throw new BusinessRuleException($"« {cible.Nom} » n'a pas la même devise ({cible.Devise}) : transfert impossible.");

        var demandes = (r.Lignes ?? []).Where(l => l.Quantite != 0).GroupBy(l => l.ProduitId)
            .Select(g => (ProduitId: g.Key, Quantite: g.Sum(l => l.Quantite))).ToList();
        if (demandes.Count == 0) throw new BusinessRuleException("Ajoutez au moins un article.");
        if (demandes.Any(d => d.Quantite < 0)) throw new BusinessRuleException("Les quantités doivent être positives.");

        var magasin = await _db.Magasins.FirstOrDefaultAsync(m => m.Id == r.MagasinSourceId && m.EstActif, ct)
            ?? throw new NotFoundException("Magasin de départ introuvable ou désactivé.");

        var id = await _db.ExecuterAsync(async () =>
        {
            var transfert = new TransfertStructure
            {
                Numero = $"TS-{DateTime.UtcNow:yyMMdd-HHmmss}",
                SourceTenantId = source.TenantId, SourceNom = source.Nom,
                CibleTenantId = cible.TenantId, CibleNom = cible.Nom,
                MagasinSourceId = magasin.Id, MagasinSourceNom = magasin.Nom,
                Note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim()[..Math.Min(500, r.Note.Trim().Length)],
                DateEnvoi = DateTime.UtcNow, EnvoyeParId = userId, EnvoyeParNom = userNom,
            };
            var motif = $"Transfert {transfert.Numero} vers {cible.Nom}";

            foreach (var (produitId, quantite) in demandes)
            {
                var p = await _db.Produits.Include(x => x.CodesBarres).FirstOrDefaultAsync(x => x.Id == produitId, ct)
                    ?? throw new NotFoundException("Article introuvable.");
                if (p.Type == TypeProduit.Service) throw new BusinessRuleException($"« {p.Libelle} » est un service : rien à transférer.");
                if (p.Type != TypeProduit.Vrac && quantite != Math.Floor(quantite))
                    throw new BusinessRuleException($"« {p.Libelle} » se gère à l'unité : saisissez une quantité entière.");

                var stock = await _db.StocksProduits.FirstOrDefaultAsync(s => s.MagasinId == magasin.Id && s.ProduitId == p.Id, ct);
                if (stock is null || stock.Quantite < quantite)
                    throw new BusinessRuleException($"« {p.Libelle} » : stock disponible {stock?.Quantite ?? 0:0.###}, transfert de {quantite:0.###} impossible.");

                var code = p.CodesBarres.OrderByDescending(c => c.EstPrincipal).Select(c => c.Code).FirstOrDefault();

                // Portions à sortir : par lot (péremption la plus proche d'abord) ou en une fois
                var portions = new List<(LotStock? Lot, decimal Quantite, decimal Cout)>();
                if (p.SuiviLots)
                {
                    var lots = await _db.Lots.Where(l => l.MagasinId == magasin.Id && l.ProduitId == p.Id && l.Statut == StatutLot.Actif && l.QuantiteRestante > 0)
                        .OrderBy(l => l.DatePeremption == null).ThenBy(l => l.DatePeremption).ThenBy(l => l.DateReception).ToListAsync(ct);
                    var reste = quantite;
                    foreach (var lot in lots)
                    {
                        if (reste <= 0) break;
                        var q = Math.Min(reste, lot.QuantiteRestante);
                        portions.Add((lot, q, lot.CoutUnitaire > 0 ? lot.CoutUnitaire : p.PrixAchatMoyen));
                        reste -= q;
                    }
                    if (reste > 0)
                        throw new BusinessRuleException($"« {p.Libelle} » : les lots ne contiennent que {quantite - reste:0.###}. Transfert de {quantite:0.###} impossible.");
                }
                else portions.Add((null, quantite, p.PrixAchatMoyen));

                foreach (var (lot, q, cout) in portions)
                {
                    stock.Quantite -= q;
                    stock.DateDernierMouvement = DateTime.UtcNow;
                    if (lot is not null)
                    {
                        lot.QuantiteRestante -= q;
                        if (lot.QuantiteRestante <= 0) lot.Statut = StatutLot.Epuise;
                    }
                    transfert.Lignes.Add(new TransfertStructureLigne
                    {
                        TransfertId = transfert.Id, ProduitSourceId = p.Id, Libelle = p.Libelle, Reference = p.Reference, CodeBarres = code,
                        Quantite = q, CoutUnitaire = cout, LotSourceId = lot?.Id, NumeroLot = lot?.NumeroLot, DatePeremption = lot?.DatePeremption,
                    });
                    _db.Mouvements.Add(new MouvementStock
                    {
                        TenantId = source.TenantId, MagasinId = magasin.Id, ProduitId = p.Id, LotId = lot?.Id,
                        Type = TypeMouvement.SortieTransfert, Quantite = -q, StockApres = stock.Quantite, CoutUnitaire = cout,
                        DocumentType = TypeDocument, DocumentId = transfert.Id, Motif = motif,
                        DateMouvement = DateTime.UtcNow, UtilisateurId = userId,
                    });
                }
            }

            _db.TransfertsStructures.Add(transfert);
            await _db.SaveChangesAsync(ct);
            return transfert.Id;
        }, ct);

        _log.LogInformation("Transfert {Id} envoyé de {Source} vers {Cible} par {User}.", id, source.TenantId, cible.TenantId, userId);
        return (await ListeAsync(tenantCourant, ct)).First(x => x.Id == id);
    }

    // ─── Annulation d'un envoi pas encore reçu (structure source ouverte) ────

    public async Task AnnulerAsync(Guid userId, Guid? tenantCourant, Guid id, CancellationToken ct)
    {
        var t = Courant(tenantCourant);
        await GroupeCommun.ExigerGerantAsync(_app, userId, t, ct);

        await _db.ExecuterAsync(async () =>
        {
            var tr = await _db.TransfertsStructures.Include(x => x.Lignes).FirstOrDefaultAsync(x => x.Id == id && x.SourceTenantId == t, ct)
                ?? throw new NotFoundException("Transfert introuvable dans cette structure.");
            if (tr.Statut != StatutTransfertStructure.Envoye)
                throw new BusinessRuleException(tr.Statut == StatutTransfertStructure.Recu ? "Ce transfert a déjà été reçu : annulation impossible." : "Ce transfert est déjà annulé.");

            var stocks = new Dictionary<Guid, StockProduit>();
            foreach (var l in tr.Lignes)
            {
                if (!stocks.TryGetValue(l.ProduitSourceId, out var stock))
                {
                    stock = await _db.StocksProduits.FirstOrDefaultAsync(s => s.MagasinId == tr.MagasinSourceId && s.ProduitId == l.ProduitSourceId, ct)
                            ?? _db.StocksProduits.Add(new StockProduit { TenantId = t, MagasinId = tr.MagasinSourceId, ProduitId = l.ProduitSourceId }).Entity;
                    stocks[l.ProduitSourceId] = stock;
                }
                stock.Quantite += l.Quantite;
                stock.DateDernierMouvement = DateTime.UtcNow;
                if (l.LotSourceId is { } lotId && await _db.Lots.FirstOrDefaultAsync(x => x.Id == lotId, ct) is { } lot)
                {
                    lot.QuantiteRestante += l.Quantite;
                    if (lot.Statut == StatutLot.Epuise && lot.QuantiteRestante > 0) lot.Statut = StatutLot.Actif;
                }
                _db.Mouvements.Add(new MouvementStock
                {
                    TenantId = t, MagasinId = tr.MagasinSourceId, ProduitId = l.ProduitSourceId, LotId = l.LotSourceId,
                    Type = TypeMouvement.EntreeTransfert, Quantite = l.Quantite, StockApres = stock.Quantite, CoutUnitaire = l.CoutUnitaire,
                    DocumentType = TypeDocument, DocumentId = tr.Id, Motif = $"Annulation du transfert {tr.Numero}",
                    DateMouvement = DateTime.UtcNow, UtilisateurId = userId,
                });
            }
            tr.Statut = StatutTransfertStructure.Annule;
            tr.DateAnnulation = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    // ─── 2. Réception (structure cible ouverte) ──────────────────────────────

    public async Task<TransfertDto> RecevoirAsync(Guid userId, string userNom, Guid? tenantCourant, Guid id, RecevoirTransfertRequest r, CancellationToken ct)
    {
        var t = Courant(tenantCourant);
        await GroupeCommun.ExigerGerantAsync(_app, userId, t, ct);
        var magasin = await _db.Magasins.FirstOrDefaultAsync(m => m.Id == r.MagasinCibleId && m.EstActif, ct)
            ?? throw new NotFoundException("Choisissez le magasin qui reçoit la marchandise.");

        await _db.ExecuterAsync(async () =>
        {
            var tr = await _db.TransfertsStructures.Include(x => x.Lignes).FirstOrDefaultAsync(x => x.Id == id && x.CibleTenantId == t, ct)
                ?? throw new NotFoundException("Transfert introuvable pour cette structure.");
            if (tr.Statut != StatutTransfertStructure.Envoye)
                throw new BusinessRuleException(tr.Statut == StatutTransfertStructure.Recu ? "Ce transfert a déjà été reçu." : "Ce transfert a été annulé par la structure qui l'envoyait.");

            var copieur = new CopieurCatalogue(_db, t);
            await copieur.ChargerAsync(ct);
            var idsSource = tr.Lignes.Select(l => l.ProduitSourceId).Distinct().ToList();
            var sources = await _db.Produits.IgnoreQueryFilters().AsNoTracking()
                .Include(p => p.CodesBarres).Include(p => p.Livre!).ThenInclude(l => l.Editeur)
                .Where(p => p.TenantId == tr.SourceTenantId && idsSource.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            var categoriesSource = await _db.Categories.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.TenantId == tr.SourceTenantId).ToDictionaryAsync(c => c.Id, ct);

            var produits = new Dictionary<Guid, Produit>();        // produit source → article d'ici
            var stocks = new Dictionary<Guid, StockProduit>();      // article d'ici → stock du magasin
            var totalAvant = new Dictionary<Guid, decimal>();       // article d'ici → stock tous magasins avant réception
            var motif = $"Transfert {tr.Numero} de {tr.SourceNom}";

            foreach (var l in tr.Lignes)
            {
                if (!produits.TryGetValue(l.ProduitSourceId, out var p))
                {
                    var src = sources.GetValueOrDefault(l.ProduitSourceId);
                    var codes = src?.CodesBarres.Select(c => c.Code).ToList() ?? (l.CodeBarres is null ? [] : [l.CodeBarres]);
                    var trouve = copieur.Correspondant(l.Reference, l.Libelle, codes);
                    p = trouve is not null
                        ? await _db.Produits.FirstAsync(x => x.Id == trouve.Id, ct)
                        : copieur.Copier(src ?? new Produit { Reference = l.Reference, Libelle = l.Libelle, PrixAchatMoyen = l.CoutUnitaire, SuiviLots = l.NumeroLot != null }, categoriesSource, []);
                    if (trouve is null) p.PrixAchatMoyen = 0;   // le coût vient de la réception ci-dessous
                    produits[l.ProduitSourceId] = p;
                    totalAvant[p.Id] = trouve is null ? 0
                        : await _db.StocksProduits.Where(s => s.ProduitId == p.Id).SumAsync(s => (decimal?)s.Quantite, ct) ?? 0;
                }
                l.ProduitCibleId = p.Id;

                if (!stocks.TryGetValue(p.Id, out var stock))
                {
                    stock = await _db.StocksProduits.FirstOrDefaultAsync(s => s.MagasinId == magasin.Id && s.ProduitId == p.Id, ct)
                            ?? _db.StocksProduits.Add(new StockProduit { TenantId = t, MagasinId = magasin.Id, ProduitId = p.Id }).Entity;
                    stocks[p.Id] = stock;
                }

                // Coût moyen pondéré avec le coût d'envoi
                var avant = totalAvant[p.Id];
                p.PrixAchatMoyen = avant <= 0 ? l.CoutUnitaire : Math.Round((avant * p.PrixAchatMoyen + l.Quantite * l.CoutUnitaire) / (avant + l.Quantite), 4);
                p.DernierPrixAchat = l.CoutUnitaire;
                totalAvant[p.Id] = avant + l.Quantite;

                stock.Quantite += l.Quantite;
                stock.DateDernierMouvement = DateTime.UtcNow;

                LotStock? lot = null;
                if (p.SuiviLots)
                {
                    var numero = (l.NumeroLot ?? tr.Numero).Trim().ToUpperInvariant();
                    lot = _db.Lots.Local.FirstOrDefault(x => x.MagasinId == magasin.Id && x.ProduitId == p.Id && x.NumeroLot == numero)
                          ?? await _db.Lots.FirstOrDefaultAsync(x => x.MagasinId == magasin.Id && x.ProduitId == p.Id && x.NumeroLot == numero, ct);
                    if (lot is null)
                    {
                        lot = new LotStock
                        {
                            TenantId = t, MagasinId = magasin.Id, ProduitId = p.Id, NumeroLot = numero, DatePeremption = l.DatePeremption,
                            DateReception = DateOnly.FromDateTime(DateTime.UtcNow), CoutUnitaire = l.CoutUnitaire,
                        };
                        _db.Lots.Add(lot);
                    }
                    lot.QuantiteInitiale += l.Quantite;
                    lot.QuantiteRestante += l.Quantite;
                    lot.Statut = StatutLot.Actif;
                }

                _db.Mouvements.Add(new MouvementStock
                {
                    TenantId = t, MagasinId = magasin.Id, ProduitId = p.Id, LotId = lot?.Id,
                    Type = TypeMouvement.EntreeTransfert, Quantite = l.Quantite, StockApres = stock.Quantite, CoutUnitaire = l.CoutUnitaire,
                    DocumentType = TypeDocument, DocumentId = tr.Id, Motif = motif,
                    DateMouvement = DateTime.UtcNow, UtilisateurId = userId,
                });
            }

            tr.Statut = StatutTransfertStructure.Recu;
            tr.MagasinCibleId = magasin.Id;
            tr.MagasinCibleNom = magasin.Nom;
            tr.DateReception = DateTime.UtcNow;
            tr.RecuParId = userId;
            tr.RecuParNom = userNom;
            await _db.SaveChangesAsync(ct);
            return true;
        }, ct);

        _log.LogInformation("Transfert {Id} reçu par {Tenant} ({User}).", id, t, userId);
        return (await ListeAsync(tenantCourant, ct)).First(x => x.Id == id);
    }
}
