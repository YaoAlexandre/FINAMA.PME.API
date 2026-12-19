using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Commerce.Core.DTOs;
using Microsoft.EntityFrameworkCore;

namespace Finama.Commerce.Infrastructure.Services;

public interface IJournalVentesService
{
    Task<JournalJourDto> ObtenirJournalAsync(DateOnly date, Guid? magasinId, CancellationToken ct = default);
}

/// <summary>
/// Fin de journée : tout est recalculé à partir des ventes, paiements et clôtures enregistrés
/// (aucune donnée dupliquée). Les ventes annulées sont listées mais exclues des totaux.
/// </summary>
public class JournalVentesService : IJournalVentesService
{
    private static readonly ModePaiement[] ModesPhysiques = [ModePaiement.Especes, ModePaiement.Carte, ModePaiement.MobileMoney];

    private readonly ICommerceDbContext _db;

    public JournalVentesService(ICommerceDbContext db)
    {
        _db = db;
    }

    public async Task<JournalJourDto> ObtenirJournalAsync(DateOnly date, Guid? magasinId, CancellationToken ct = default)
    {
        var magasin = await ResoudreMagasinAsync(magasinId, ct);

        // Journée calendaire (UTC = heure de Lomé)
        var debut = date.ToDateTime(TimeOnly.MinValue);
        var fin = debut.AddDays(1);

        var ventes = await _db.Ventes
            .AsNoTracking()
            .Include(v => v.Lignes)
            .Include(v => v.Paiements)
            .Where(v => v.MagasinId == magasin.Id && v.DateVente >= debut && v.DateVente < fin)
            .OrderBy(v => v.DateVente)
            .ToListAsync(ct);

        var validees = ventes.Where(v => v.Statut == StatutVente.Validee).ToList();

        // Sessions ouvertes ce jour-là, ou ayant encaissé ce jour-là
        var sessionIds = ventes.Select(v => v.SessionCaisseId).Distinct().ToList();
        var sessions = await _db.Sessions
            .AsNoTracking()
            .Where(s => s.MagasinId == magasin.Id &&
                        ((s.DateOuverture >= debut && s.DateOuverture < fin) || sessionIds.Contains(s.Id)))
            .OrderBy(s => s.DateOuverture)
            .ToListAsync(ct);

        var idsSessions = sessions.Select(s => s.Id).ToList();
        var clotures = await _db.Clotures
            .AsNoTracking()
            .Include(c => c.Lignes)
            .Where(c => idsSessions.Contains(c.SessionCaisseId))
            .ToListAsync(ct);

        // Paiements de TOUTE la session (une session peut déborder sur la veille/le lendemain)
        var paiementsSessions = await (from p in _db.Paiements
                                       join v in _db.Ventes on p.VenteId equals v.Id
                                       where idsSessions.Contains(p.SessionCaisseId) && v.Statut == StatutVente.Validee
                                       select p).AsNoTracking().ToListAsync(ct);

        var caisseIds = ventes.Select(v => v.CaisseId).Concat(sessions.Select(s => s.CaisseId)).Distinct().ToList();
        var caisses = await _db.Caisses.AsNoTracking()
            .Where(c => caisseIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Libelle, ct);

        var clientIds = ventes.Where(v => v.ClientId.HasValue).Select(v => v.ClientId!.Value)
            .Concat(ventes.Where(v => v.LivreurId.HasValue).Select(v => v.LivreurId!.Value)).Distinct().ToList();
        var clients = await _db.Clients.AsNoTracking()
            .Where(c => clientIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, ct);

        // ── Encaissements du jour par mode ──
        var paiementsJour = validees.SelectMany(v => v.Paiements).ToList();
        var encaissements = Enum.GetValues<ModePaiement>()
            .Select(m => new EncaissementModeDto(
                m,
                paiementsJour.Where(p => p.Mode == m).Sum(p => p.Montant),
                paiementsJour.Count(p => p.Mode == m)))
            .Where(e => e.NbOperations > 0)
            .ToList();

        // Espèces sorties des caisses (dépenses payées au comptant) : retirées du théorique, comme au rapport Z
        var detailSorties = await _db.SortiesCaisse.AsNoTracking()
            .Where(x => idsSessions.Contains(x.SessionCaisseId) && !x.IsDeleted)
            .OrderBy(x => x.DateSortie).ToListAsync(ct);
        var sorties = detailSorties.GroupBy(x => x.SessionCaisseId).ToDictionary(g => g.Key, g => g.Sum(x => x.Montant));

        // ── Sessions : théorique / déclaré / écart (même calcul que le rapport Z) ──
        var sessionsDto = sessions.Select(s =>
        {
            var cloture = clotures.FirstOrDefault(c => c.SessionCaisseId == s.Id);
            var lignes = ModesPhysiques.Select(mode =>
            {
                var theorique = paiementsSessions.Where(p => p.SessionCaisseId == s.Id && p.Mode == mode).Sum(p => p.Montant)
                                + (mode == ModePaiement.Especes ? s.FondDeCaisse - sorties.GetValueOrDefault(s.Id) : 0);
                var decl = cloture?.Lignes.FirstOrDefault(l => l.Mode == mode);
                return new ClotureLigneJourDto(mode, theorique, decl?.MontantDeclare, decl is null ? null : decl.MontantDeclare - theorique);
            }).ToList();

            return new SessionJourDto(
                s.Id, caisses.GetValueOrDefault(s.CaisseId, "Caisse"), s.DateOuverture, s.DateCloture, s.FondDeCaisse,
                s.Statut == StatutSession.Cloturee, lignes, cloture?.EcartTotal, cloture?.Commentaire, sorties.GetValueOrDefault(s.Id),
                detailSorties.Where(x => x.SessionCaisseId == s.Id)
                    .Select(x => new SortieCaisseJourDto(x.DateSortie, x.Motif, x.Montant, x.SaisiParNom)).ToList());
        }).ToList();

        // ── Tickets ──
        var tickets = ventes.Select(v => new TicketJourDto(
            v.Id, v.NumeroTicket, v.DateVente, caisses.GetValueOrDefault(v.CaisseId, "Caisse"),
            v.ClientId is { } cid && clients.TryGetValue(cid, out var cl) ? cl.Nom : null,
            v.TotalHT, v.TotalTVA, v.TotalRemise, v.TotalTTC, v.RenduMonnaie,
            v.Statut == StatutVente.Annulee, v.MotifAnnulation,
            v.Lignes.Select(l => new TicketLigneJourDto(l.Libelle, l.Quantite, l.PrixUnitaireTTC, l.RemiseMontant, l.MontantTTC)).ToList(),
            v.Paiements.Select(p => new TicketPaiementJourDto(p.Mode, p.Montant, p.Reference)).ToList()))
            .ToList();

        // ── Articles vendus (marge au coût moyen enregistré au moment de la vente) ──
        var articles = validees.SelectMany(v => v.Lignes)
            .GroupBy(l => l.ProduitId)
            .Select(g =>
            {
                var cout = g.Sum(l => l.CoutUnitaire * l.Quantite);
                var ht = g.Sum(l => l.MontantHT);
                return new ArticleVenduDto(
                    g.Key, g.First().Libelle, g.Sum(l => l.Quantite),
                    g.Sum(l => l.MontantTTC), ht, Math.Round(cout, 2), Math.Round(ht - cout, 2));
            })
            .OrderByDescending(a => a.ChiffreAffairesTTC)
            .ToList();

        // ── Crédits accordés ce jour ──
        var credits = validees
            .Where(v => (v.LivreurId ?? v.ClientId).HasValue)   // livraison : le crédit est dû par le livreur
            .Select(v => new { ClientId = (v.LivreurId ?? v.ClientId)!.Value, Livraison = v.LivreurId.HasValue, Credit = v.Paiements.Where(p => p.Mode == ModePaiement.Credit).Sum(p => p.Montant) })
            .Where(x => x.Credit > 0)
            .GroupBy(x => (x.ClientId, x.Livraison))
            .Select(g =>
            {
                // Un livreur : l'argent des livraisons et son crédit personnel sont deux lignes distinctes
                var c = clients[g.Key.ClientId];
                return g.Key.Livraison
                    ? new CreditJourDto(g.Key.ClientId, $"{c.Nom} (livraisons)", c.Telephone, g.Sum(x => x.Credit), c.SoldeLivreur, c.PlafondLivreur)
                    : new CreditJourDto(g.Key.ClientId, c.Nom, c.Telephone, g.Sum(x => x.Credit), c.SoldeCredit, c.PlafondCredit);
            })
            .OrderByDescending(c => c.CreditDuJour)
            .ToList();

        var coutTotal = articles.Sum(a => a.Cout);
        var totalHT = validees.Sum(v => v.TotalHT);

        // ── Retours d'articles faits ce jour (le ticket peut être plus ancien) ──
        var retours = await (from r in _db.RetoursVente.AsNoTracking().Include(x => x.Lignes)
                             join v in _db.Ventes on r.VenteId equals v.Id
                             where r.MagasinId == magasin.Id && r.DateRetour >= debut && r.DateRetour < fin
                             orderby r.DateRetour
                             select new { r, v.NumeroTicket }).ToListAsync(ct);
        var idsClientsRetour = retours.Where(x => x.r.ClientId.HasValue).Select(x => x.r.ClientId!.Value).Except(clients.Keys).ToList();
        var nomsRetour = await _db.Clients.AsNoTracking().Where(c => idsClientsRetour.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Nom, ct);
        var retoursDto = retours.Select(x => new RetourJourDto(
            x.r.VenteId, x.r.Numero, x.NumeroTicket, x.r.DateRetour,
            x.r.ClientId is { } rc ? (clients.TryGetValue(rc, out var c1) ? c1.Nom : nomsRetour.GetValueOrDefault(rc)) : null,
            x.r.TotalTTC, x.r.Mode, x.r.Motif, x.r.SaisiParNom,
            x.r.Lignes.Select(l => new TicketLigneJourDto(l.Libelle, l.Quantite, l.PrixUnitaireTTC, 0, l.MontantTTC)).ToList())).ToList();

        // ── Ventes offertes (remise de 100 %) : le stock est sorti sans encaissement, à surveiller ──
        var offerts = validees.Where(v => v.TotalTTC == 0 && v.Lignes.Any())
            .Select(v => new OffertJourDto(
                v.Id, v.NumeroTicket, v.DateVente, caisses.GetValueOrDefault(v.CaisseId, ""),
                v.ClientId is { } oc && clients.TryGetValue(oc, out var co) ? co.Nom : null,
                v.Lignes.Sum(l => l.PrixUnitaireTTC * l.Quantite), Math.Round(v.Lignes.Sum(l => l.CoutUnitaire * l.Quantite), 2),
                v.CaissierId, v.RemiseAutoriseeParId,
                v.Lignes.Select(l => new TicketLigneJourDto(l.Libelle, l.Quantite, l.PrixUnitaireTTC, l.RemiseMontant, l.MontantTTC)).ToList()))
            .ToList();

        return new JournalJourDto(
            date, magasin.Id, magasin.Nom,
            validees.Count, ventes.Count - validees.Count,
            validees.Sum(v => v.TotalTTC), totalHT, validees.Sum(v => v.TotalTVA), validees.Sum(v => v.TotalRemise),
            coutTotal, Math.Round(totalHT - coutTotal, 2),
            encaissements, sessionsDto, tickets, articles, credits, retoursDto, offerts);
    }

    private async Task<Magasin> ResoudreMagasinAsync(Guid? magasinId, CancellationToken ct)
    {
        Magasin? magasin = null;
        if (magasinId is { } id && id != Guid.Empty)
            magasin = await _db.Magasins.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);

        magasin ??= await _db.Magasins.AsNoTracking()
            .Where(m => m.EstActif && m.Type == TypeMagasin.PointDeVente)
            .OrderByDescending(m => m.EstPrincipal)
            .ThenBy(m => m.Nom)
            .FirstOrDefaultAsync(ct);

        return magasin ?? throw new BusinessRuleException("Aucun point de vente actif.");
    }
}
