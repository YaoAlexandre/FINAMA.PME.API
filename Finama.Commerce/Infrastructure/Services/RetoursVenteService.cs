using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Commerce.Core.DTOs;
using Microsoft.EntityFrameworkCore;

namespace Finama.Commerce.Infrastructure.Services;

/// <summary>
/// Retour d'articles sur un ticket : une partie ou tout, même après la clôture de la caisse.
/// Le ticket ne change pas ; le retour réintègre le stock (même magasin, même lot), rembourse le client
/// (espèces sorties de la caisse ouverte, carte, Mobile Money) ou diminue sa dette, et retire les points gagnés en proportion.
/// </summary>
public interface IRetoursVenteService
{
    Task<RetourPossibleDto> RetourPossibleAsync(Guid venteId, CancellationToken ct = default);
    Task<ResultatRetourDto> CreerAsync(Guid venteId, CreerRetourRequest request, Guid autoriseParId, string saisiParNom, CancellationToken ct = default);
}

public class RetoursVenteService : IRetoursVenteService
{
    private static readonly ModePaiement[] ModesRemboursement = { ModePaiement.Especes, ModePaiement.Carte, ModePaiement.MobileMoney, ModePaiement.Credit };

    private readonly ICommerceDbContext _db;
    private readonly ICurrentUser _currentUser;

    public RetoursVenteService(ICommerceDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<RetourPossibleDto> RetourPossibleAsync(Guid venteId, CancellationToken ct = default)
    {
        var vente = await _db.Ventes.AsNoTracking().Include(v => v.Lignes).Include(v => v.Paiements).AsSplitQuery()
            .FirstOrDefaultAsync(v => v.Id == venteId, ct) ?? throw new NotFoundException("Ticket introuvable.");

        var retours = await RetoursAsync(venteId, suivi: false, ct);
        var rendues = QuantitesRendues(retours);
        var clientNom = vente.ClientId is { } cid ? await _db.Clients.AsNoTracking().Where(c => c.Id == cid).Select(c => c.Nom).FirstOrDefaultAsync(ct) : null;
        var livreurNom = vente.LivreurId is { } lid ? await _db.Clients.AsNoTracking().Where(c => c.Id == lid).Select(c => c.Nom).FirstOrDefaultAsync(ct) : null;

        return new RetourPossibleDto(
            vente.Id, vente.NumeroTicket, vente.DateVente, vente.Statut == StatutVente.Annulee,
            clientNom, livreurNom, vente.TotalTTC,
            await CreditDeductibleAsync(vente, retours, ct),
            await SessionOuverteAsync(vente, ct) is not null,
            await BlocageAsync(vente, ct),
            vente.Lignes.Select(l => new LigneRetourPossibleDto(l.Id, l.Libelle, l.Quantite, rendues.GetValueOrDefault(l.Id),
                l.Quantite > 0 ? MoneyMath.Arrondir(l.MontantTTC / l.Quantite) : 0)).ToList(),
            retours.Select(VersDto).ToList());
    }

    public async Task<ResultatRetourDto> CreerAsync(Guid venteId, CreerRetourRequest request, Guid autoriseParId, string saisiParNom, CancellationToken ct = default)
    {
        var motif = (request.Motif ?? "").Trim();
        if (motif.Length < 3) throw new BusinessRuleException("Indiquez le motif du retour.");
        if (motif.Length > 200) motif = motif[..200];
        if (!ModesRemboursement.Contains(request.Mode)) throw new BusinessRuleException("Choisissez comment le client est remboursé.");
        var demandes = (request.Lignes ?? []).Where(l => l.Quantite > 0).GroupBy(l => l.VenteLigneId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantite));
        if (demandes.Count == 0) throw new BusinessRuleException("Indiquez la quantité rendue pour au moins un article.");

        return await _db.ExecuterAsync(async () =>
        {
            var vente = await _db.Ventes.Include(v => v.Lignes).Include(v => v.Paiements).AsSplitQuery()
                .FirstOrDefaultAsync(v => v.Id == venteId, ct) ?? throw new NotFoundException("Ticket introuvable.");
            if (await BlocageAsync(vente, ct) is { } blocage) throw new BusinessRuleException(blocage);

            var anciens = await RetoursAsync(venteId, suivi: false, ct);
            var rendues = QuantitesRendues(anciens);
            var renduesTtc = anciens.SelectMany(r => r.Lignes).GroupBy(l => l.VenteLigneId).ToDictionary(g => g.Key, g => g.Sum(x => x.MontantTTC));
            var maintenant = DateTime.UtcNow;

            var retour = new RetourVente
            {
                TenantId = _currentUser.TenantId,
                VenteId = vente.Id,
                DateRetour = maintenant,
                MagasinId = vente.MagasinId,
                ClientId = vente.ClientId,
                Motif = motif,
                Mode = request.Mode,
                SaisiParId = _currentUser.UserId,
                SaisiParNom = saisiParNom,
                AutoriseParId = autoriseParId
            };

            foreach (var (ligneId, quantite) in demandes)
            {
                var l = vente.Lignes.FirstOrDefault(x => x.Id == ligneId)
                    ?? throw new BusinessRuleException("Un article demandé ne fait pas partie de ce ticket.");
                var reste = l.Quantite - rendues.GetValueOrDefault(l.Id);
                if (quantite > reste)
                    throw new BusinessRuleException(reste <= 0
                        ? $"« {l.Libelle} » a déjà été entièrement rendu."
                        : $"« {l.Libelle} » : {reste:0.###} au plus peut encore être rendu.");

                // Tout le reste rendu : on reprend exactement le montant restant (pas d'écart d'arrondi)
                var ttc = quantite == reste
                    ? l.MontantTTC - renduesTtc.GetValueOrDefault(l.Id)
                    : MoneyMath.Arrondir(l.MontantTTC * quantite / l.Quantite);
                var (ht, tva) = MoneyMath.Decomposer(ttc, l.TauxTva);

                retour.Lignes.Add(new RetourVenteLigne
                {
                    TenantId = _currentUser.TenantId,
                    VenteLigneId = l.Id,
                    ProduitId = l.ProduitId,
                    Libelle = l.Libelle,
                    Quantite = quantite,
                    PrixUnitaireTTC = MoneyMath.Arrondir(ttc / quantite),
                    MontantHT = ht,
                    MontantTVA = tva,
                    MontantTTC = ttc
                });
            }

            retour.TotalTTC = retour.Lignes.Sum(x => x.MontantTTC);
            retour.TotalHT = retour.Lignes.Sum(x => x.MontantHT);
            retour.TotalTVA = retour.Lignes.Sum(x => x.MontantTVA);

            // ── Remboursement ──
            Client? debiteur = null;
            if (request.Mode == ModePaiement.Credit)
            {
                var deductible = await CreditDeductibleAsync(vente, anciens, ct);
                if (deductible <= 0)
                    throw new BusinessRuleException("Ce ticket n'a pas été payé à crédit, ou cette dette est déjà réglée : remboursez en espèces, carte ou Mobile Money.");
                if (retour.TotalTTC > deductible)
                    throw new BusinessRuleException($"Il ne reste que {deductible:N0} de dette sur ce ticket : remboursez le retour ({retour.TotalTTC:N0}) autrement, ou rendez moins d'articles.");
                debiteur = await _db.Clients.FirstAsync(c => c.Id == (vente.LivreurId ?? vente.ClientId), ct);
                if (vente.LivreurId is not null) debiteur.SoldeLivreur -= retour.TotalTTC;
                else debiteur.SoldeCredit -= retour.TotalTTC;
            }

            retour.Numero = await ProchainNumeroAsync(maintenant.Year, ct);

            if (request.Mode == ModePaiement.Especes && await SessionOuverteAsync(vente, ct) is { } session)
            {
                // Les espèces rendues sortent de la caisse ouverte : retirées des espèces attendues à la clôture
                retour.SessionCaisseId = session.Id;
                _db.SortiesCaisse.Add(new SortieCaisse
                {
                    TenantId = _currentUser.TenantId,
                    SessionCaisseId = session.Id,
                    CaisseId = session.CaisseId,
                    DateSortie = maintenant,
                    Montant = retour.TotalTTC,
                    Motif = $"Retour {retour.Numero} (ticket {vente.NumeroTicket})",
                    Source = "RETOUR",
                    SourceId = retour.Id,
                    SaisiParNom = saisiParNom
                });
            }

            // ── Stock : réintégré dans le magasin et les lots d'où les articles sont sortis ──
            await ReintegrerStockAsync(vente, retour, maintenant, ct);

            // ── Fidélité : points gagnés retirés en proportion du montant rendu ──
            if (vente.ClientId is { } clientId && vente.TotalTTC > 0)
            {
                var gagnes = await _db.MouvementsFidelite.Where(f => f.VenteId == vente.Id && f.Type == TypeMouvementFidelite.Gain).SumAsync(f => (int?)f.Points, ct) ?? 0;
                var dejaRetires = await _db.MouvementsFidelite
                    .Where(f => f.VenteId == vente.Id && f.Type == TypeMouvementFidelite.Ajustement && f.Motif != null && f.Motif.StartsWith("Retour"))
                    .SumAsync(f => (int?)f.Points, ct) ?? 0;
                var cumulRendu = anciens.Sum(r => r.TotalTTC) + retour.TotalTTC;
                var aRetirer = (int)Math.Floor(gagnes * Math.Min(1m, cumulRendu / vente.TotalTTC)) + dejaRetires;   // dejaRetires est négatif
                var client = debiteur?.Id == clientId ? debiteur : await _db.Clients.FirstOrDefaultAsync(c => c.Id == clientId, ct);
                if (aRetirer > 0 && client is not null)
                {
                    aRetirer = Math.Min(aRetirer, client.PointsFidelite);
                    if (aRetirer > 0)
                    {
                        client.PointsFidelite -= aRetirer;
                        _db.MouvementsFidelite.Add(new MouvementFidelite
                        {
                            TenantId = _currentUser.TenantId,
                            ClientId = client.Id,
                            VenteId = vente.Id,
                            Type = TypeMouvementFidelite.Ajustement,
                            Points = -aRetirer,
                            SoldeApres = client.PointsFidelite,
                            Motif = $"Retour {retour.Numero} (ticket {vente.NumeroTicket})",
                            DateMouvement = maintenant
                        });
                    }
                }
            }

            _db.RetoursVente.Add(retour);
            await _db.SaveChangesAsync(ct);

            var message = request.Mode switch
            {
                ModePaiement.Credit => $"Retour {retour.Numero} enregistré : {retour.TotalTTC:N0} déduits de la dette{(debiteur is null ? "" : $" de {debiteur.Nom}")}.",
                ModePaiement.Especes when retour.SessionCaisseId is not null => $"Retour {retour.Numero} enregistré. Rendez {retour.TotalTTC:N0} en espèces : ils sont retirés de votre caisse.",
                ModePaiement.Especes => $"Retour {retour.Numero} enregistré. Rendez {retour.TotalTTC:N0} en espèces (aucune caisse ouverte : le montant ne sort pas d'une caisse).",
                _ => $"Retour {retour.Numero} enregistré. Remboursez {retour.TotalTTC:N0} au client."
            };
            return new ResultatRetourDto(VersDto(retour), message);
        }, ct);
    }

    // ─────────────────────────────── Détails ───────────────────────────────

    private async Task<string?> BlocageAsync(Vente vente, CancellationToken ct)
    {
        if (vente.Statut == StatutVente.Annulee) return $"Le ticket {vente.NumeroTicket} est annulé : aucun retour possible.";
        if (await _db.NormalisationsEmecef.AnyAsync(n => n.VenteId == vente.Id && n.Statut == StatutEmecef.Normalisee, ct))
            return "Ticket normalisé e-MECeF : le retour partiel n'est pas encore pris en charge. Annulez le ticket (caisse ouverte) puis refaites la vente.";
        return null;
    }

    /// <summary>Crédit du ticket (client ou livreur) moins ce que les retours ont déjà déduit, plafonné à la dette actuelle.</summary>
    private async Task<decimal> CreditDeductibleAsync(Vente vente, List<RetourVente> retours, CancellationToken ct)
    {
        var credit = vente.Paiements.Where(p => p.Mode == ModePaiement.Credit).Sum(p => p.Montant)
                     - retours.Where(r => r.Mode == ModePaiement.Credit).Sum(r => r.TotalTTC);
        if (credit <= 0) return 0;
        var debiteurId = vente.LivreurId ?? vente.ClientId;
        if (debiteurId is null) return 0;
        var dette = await _db.Clients.AsNoTracking().Where(c => c.Id == debiteurId)
            .Select(c => vente.LivreurId != null ? c.SoldeLivreur : c.SoldeCredit).FirstOrDefaultAsync(ct);
        return Math.Max(0, Math.Min(credit, dette));
    }

    /// <summary>Caisse ouverte de l'utilisateur (de préférence dans le magasin du ticket), sinon celle du ticket si elle est encore ouverte.</summary>
    private async Task<SessionCaisse?> SessionOuverteAsync(Vente vente, CancellationToken ct)
        => await _db.Sessions.Where(s => s.Statut == StatutSession.Ouverte && s.CaissierId == _currentUser.UserId)
               .OrderByDescending(s => s.MagasinId == vente.MagasinId).ThenByDescending(s => s.DateOuverture).FirstOrDefaultAsync(ct)
           ?? await _db.Sessions.FirstOrDefaultAsync(s => s.Id == vente.SessionCaisseId && s.Statut == StatutSession.Ouverte, ct);

    private async Task ReintegrerStockAsync(Vente vente, RetourVente retour, DateTime maintenant, CancellationToken ct)
    {
        var produitIds = retour.Lignes.Select(l => l.ProduitId).Distinct().ToList();
        var mouvements = await _db.Mouvements
            .Where(m => m.DocumentId == vente.Id && produitIds.Contains(m.ProduitId) && (m.DocumentType == "VENTE" || m.DocumentType == "RETOUR"))
            .ToListAsync(ct);
        var lotIds = mouvements.Where(m => m.LotId != null).Select(m => m.LotId!.Value).Distinct().ToList();
        var lots = await _db.Lots.Where(l => lotIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);

        foreach (var ligne in retour.Lignes)
        {
            var sorties = mouvements.Where(m => m.ProduitId == ligne.ProduitId && m.DocumentType == "VENTE" && m.Quantite < 0).ToList();
            if (sorties.Count == 0) continue;   // service ou article sans stock : rien à réintégrer

            var magasinId = sorties[0].MagasinId;
            var stock = await _db.StocksProduits.FirstOrDefaultAsync(s => s.MagasinId == magasinId && s.ProduitId == ligne.ProduitId, ct);
            var courant = stock?.Quantite ?? 0;

            // Par lot : ce qui en est sorti moins ce qui y est déjà revenu ; on remplit d'abord le dernier lot servi
            var parLot = sorties.GroupBy(m => m.LotId)
                .Select(g => new
                {
                    LotId = g.Key,
                    Disponible = g.Sum(m => -m.Quantite)
                                 - mouvements.Where(m => m.DocumentType == "RETOUR" && m.ProduitId == ligne.ProduitId && m.LotId == g.Key).Sum(m => m.Quantite),
                    Cout = g.First().CoutUnitaire
                })
                .Reverse().ToList();

            var reste = ligne.Quantite;
            foreach (var lot in parLot)
            {
                if (reste <= 0) break;
                var qte = Math.Min(reste, Math.Max(0, lot.Disponible));
                if (qte <= 0) continue;
                Entree(lot.LotId, qte, lot.Cout);
                reste -= qte;
            }
            if (reste > 0) Entree(parLot.FirstOrDefault()?.LotId, reste, sorties[0].CoutUnitaire);

            if (stock is not null)
            {
                stock.Quantite = courant;
                stock.DateDernierMouvement = maintenant;
            }

            void Entree(Guid? lotId, decimal qte, decimal? cout)
            {
                courant += qte;
                if (lotId is { } id && lots.TryGetValue(id, out var lot))
                {
                    lot.QuantiteRestante += qte;
                    if (lot.Statut == StatutLot.Epuise && lot.QuantiteRestante > 0) lot.Statut = StatutLot.Actif;
                }
                var m = new MouvementStock
                {
                    TenantId = _currentUser.TenantId,
                    MagasinId = magasinId,
                    ProduitId = ligne.ProduitId,
                    LotId = lotId,
                    Type = TypeMouvement.EntreeRetourClient,
                    Quantite = qte,
                    StockApres = courant,
                    CoutUnitaire = cout,
                    DocumentType = "RETOUR",
                    DocumentId = vente.Id,
                    Motif = $"Retour {retour.Numero} (ticket {vente.NumeroTicket}) : {retour.Motif}",
                    DateMouvement = maintenant,
                    UtilisateurId = _currentUser.UserId
                };
                _db.Mouvements.Add(m);
                mouvements.Add(m);
            }
        }
    }

    private async Task<List<RetourVente>> RetoursAsync(Guid venteId, bool suivi, CancellationToken ct)
    {
        var q = _db.RetoursVente.Include(r => r.Lignes).Where(r => r.VenteId == venteId);
        if (!suivi) q = q.AsNoTracking();
        return await q.OrderBy(r => r.DateRetour).ToListAsync(ct);
    }

    private static Dictionary<Guid, decimal> QuantitesRendues(List<RetourVente> retours)
        => retours.SelectMany(r => r.Lignes).GroupBy(l => l.VenteLigneId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantite));

    private static RetourVenteDto VersDto(RetourVente r)
        => new(r.Id, r.Numero, r.DateRetour, r.Motif, r.Mode, r.TotalTTC, r.SaisiParNom, r.SessionCaisseId is not null,
               r.Lignes.Select(l => new RetourVenteLigneDto(l.Libelle, l.Quantite, l.MontantTTC)).ToList());

    /// <summary>Numéro continu par année (R-2026-000001), incrémenté dans la transaction du retour.</summary>
    private async Task<string> ProchainNumeroAsync(int annee, CancellationToken ct)
    {
        const string sql = @"
IF NOT EXISTS (SELECT 1 FROM SequencesDocuments WITH (UPDLOCK, HOLDLOCK) WHERE TenantId = {0} AND Cle = {1} AND Annee = {2})
    INSERT INTO SequencesDocuments (Id, TenantId, Cle, Annee, DernierNumero) VALUES (NEWID(), {0}, {1}, {2}, 0);
UPDATE SequencesDocuments SET DernierNumero = DernierNumero + 1
OUTPUT INSERTED.DernierNumero AS Value
WHERE TenantId = {0} AND Cle = {1} AND Annee = {2};";
        var r = await _db.Database.SqlQueryRaw<long>(sql, _currentUser.TenantId, "RETOUR", annee).ToListAsync(ct);
        return $"R-{annee}-{r.Single():D6}";
    }
}
