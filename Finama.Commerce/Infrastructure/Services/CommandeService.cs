using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Commerce.Core.DTOs;
using Microsoft.EntityFrameworkCore;

namespace Finama.Commerce.Infrastructure.Services;

/// <summary>
/// Commandes clients : réserver des articles pour un client avant la vente finale.
/// La réservation ne touche pas au stock physique ; elle réduit le stock VENDABLE (stock − réservé).
/// La vente finale passe par la caisse (CreerVenteRequest.CommandeId) ; l'annulation libère la réservation.
/// Une commande se prend même sans stock (produit à fabriquer ou à racheter) : le contrôle se fait à la vente finale.
/// Une commande datée pour plus tard ne réserve qu'à partir de sa date.
/// </summary>
public interface ICommandeService
{
    Task<List<CommandeDto>> ListerAsync(StatutCommande? statut, Guid? magasinId, CancellationToken ct = default);
    Task<List<BesoinCommandeDto>> BesoinsAsync(Guid? magasinId, CancellationToken ct = default);
    Task<CommandeDto?> ObtenirAsync(Guid id, CancellationToken ct = default);
    Task<CommandeDto> CreerAsync(CreerCommandeRequest request, CancellationToken ct = default);
    Task<CommandeDto> AnnulerAsync(Guid id, string? motif, CancellationToken ct = default);
    Task<CommandeDto> ChangerDateAsync(Guid id, DateTime? datePrevue, CancellationToken ct = default);
    Task<int> NombreEnAttenteAsync(Guid? magasinId, CancellationToken ct = default);
}

public class CommandeService : ICommandeService
{
    private readonly ICommerceDbContext _db;
    private readonly ICurrentUser _currentUser;

    public CommandeService(ICommerceDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<List<CommandeDto>> ListerAsync(StatutCommande? statut, Guid? magasinId, CancellationToken ct = default)
    {
        var q = _db.Commandes.AsNoTracking().Include(c => c.Lignes).AsQueryable();
        if (statut is { } s) q = q.Where(c => c.Statut == s);
        if (magasinId is { } m) q = q.Where(c => c.MagasinId == m);
        // En attente : par date prévue puis les plus anciennes d'abord (à traiter) ; sinon les plus récentes
        q = statut == StatutCommande.EnAttente
            ? q.OrderBy(c => c.DatePrevue ?? c.DateCommande.Date).ThenBy(c => c.DateCommande)
            : q.OrderByDescending(c => c.DateCommande);
        var commandes = await q.Take(300).ToListAsync(ct);
        return await VersDtosAsync(commandes, ct);
    }

    public async Task<CommandeDto?> ObtenirAsync(Guid id, CancellationToken ct = default)
    {
        var c = await _db.Commandes.AsNoTracking().Include(x => x.Lignes).FirstOrDefaultAsync(x => x.Id == id, ct);
        return c is null ? null : (await VersDtosAsync([c], ct)).Single();
    }

    public Task<int> NombreEnAttenteAsync(Guid? magasinId, CancellationToken ct = default)
        => _db.Commandes.CountAsync(c => c.Statut == StatutCommande.EnAttente && (magasinId == null || c.MagasinId == magasinId), ct);

    public async Task<CommandeDto> CreerAsync(CreerCommandeRequest request, CancellationToken ct = default)
    {
        if (request.Lignes is null || request.Lignes.Count == 0)
            throw new BusinessRuleException("La commande est vide.");
        if (request.Lignes.Any(l => l.Quantite <= 0))
            throw new BusinessRuleException("Quantité invalide.");
        if (request.FraisLivraison < 0)
            throw new BusinessRuleException("Frais de livraison invalides.");
        var datePrevue = NormaliserDatePrevue(request.DatePrevue);

        var id = await _db.ExecuterAsync(async () =>
        {
            if (!await _db.Magasins.AnyAsync(m => m.Id == request.MagasinId, ct))
                throw new NotFoundException("Point de vente introuvable.");

            Client? client = null;
            if (request.ClientId is { } clientId)
                client = await _db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == clientId, ct)
                    ?? throw new NotFoundException("Client introuvable.");
            if (request.LivreurId is { } livreurId && !await _db.Clients.AnyAsync(c => c.Id == livreurId && c.EstLivreur, ct))
                throw new NotFoundException("Livreur introuvable.");

            // Une ligne par article (deux saisies du même article sont additionnées)
            var lignes = request.Lignes.GroupBy(l => l.ProduitId).Select(g => new { ProduitId = g.Key, Quantite = g.Sum(x => x.Quantite) }).ToList();
            var ids = lignes.Select(l => l.ProduitId).ToList();
            var produits = await _db.Produits.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            // Pas de contrôle de stock ici : une commande se prend aussi pour ce qui reste à produire ou à racheter.
            // Le stock est vérifié à la vente finale ; la page Commandes montre ce qu'il manque (BesoinsAsync).

            var commande = new Commande
            {
                TenantId = _currentUser.TenantId,
                Numero = await ProchainNumeroAsync(DateTime.UtcNow.Year, ct),
                MagasinId = request.MagasinId,
                DateCommande = DateTime.UtcNow,
                CreeParId = _currentUser.UserId,
                ClientId = client?.Id,
                ClientNom = client?.Nom,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim()[..Math.Min(200, request.Note.Trim().Length)],
                LivreurId = request.LivreurId,
                LieuLivraison = request.LivreurId is null || string.IsNullOrWhiteSpace(request.LieuLivraison) ? null : request.LieuLivraison.Trim(),
                FraisLivraison = request.LivreurId is null ? 0 : request.FraisLivraison,
                DatePrevue = datePrevue
            };

            foreach (var l in lignes)
            {
                if (!produits.TryGetValue(l.ProduitId, out var produit) || !produit.EstActif)
                    throw new NotFoundException("Article introuvable ou inactif.");
                if (produit.HorsCaisse)
                    throw new BusinessRuleException($"« {produit.Libelle} » est marqué « Non vendu en caisse » (matière première, emballage…).");
                if (!produit.EstVenduAuPoids && produit.Unite == UniteMesure.Piece && l.Quantite != decimal.Truncate(l.Quantite))
                    throw new BusinessRuleException($"« {produit.Libelle} » ne se vend qu'à l'unité.");

                commande.Lignes.Add(new CommandeLigne
                {
                    TenantId = _currentUser.TenantId,
                    ProduitId = produit.Id,
                    Libelle = produit.Libelle,
                    Quantite = l.Quantite,
                    PrixUnitaireTTC = produit.PrixVenteTTC
                });
            }
            commande.TotalEstime = MoneyMath.Arrondir(commande.Lignes.Sum(x => x.PrixUnitaireTTC * x.Quantite));

            _db.Commandes.Add(commande);
            await _db.SaveChangesAsync(ct);
            return commande.Id;
        }, ct);

        return (await ObtenirAsync(id, ct))!;
    }

    public async Task<CommandeDto> AnnulerAsync(Guid id, string? motif, CancellationToken ct = default)
    {
        var commande = await _db.Commandes.FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException("Commande introuvable.");
        if (commande.Statut != StatutCommande.EnAttente)
            throw new BusinessRuleException(commande.Statut == StatutCommande.Vendue ? "Cette commande est déjà vendue." : "Cette commande est déjà annulée.");

        commande.Statut = StatutCommande.Annulee;
        commande.DateCloture = DateTime.UtcNow;
        commande.ClotureParId = _currentUser.UserId;
        commande.MotifAnnulation = string.IsNullOrWhiteSpace(motif) ? null : motif.Trim()[..Math.Min(200, motif.Trim().Length)];
        await _db.SaveChangesAsync(ct);
        return (await ObtenirAsync(id, ct))!;
    }

    /// <summary>
    /// Change la date « pour le » d'une commande en attente (null ou aujourd'hui = tout de suite).
    /// Seule la réservation change : avancée à aujourd'hui, les articles sont réservés dès maintenant.
    /// </summary>
    public async Task<CommandeDto> ChangerDateAsync(Guid id, DateTime? datePrevue, CancellationToken ct = default)
    {
        var date = NormaliserDatePrevue(datePrevue);
        var commande = await _db.Commandes.FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException("Commande introuvable.");
        if (commande.Statut != StatutCommande.EnAttente)
            throw new BusinessRuleException(commande.Statut == StatutCommande.Vendue ? "Cette commande est déjà vendue." : "Cette commande est annulée.");

        commande.DatePrevue = date;
        await _db.SaveChangesAsync(ct);
        return (await ObtenirAsync(id, ct))!;
    }

    /// <summary>Date « pour le » : pas dans le passé, un an au plus ; aujourd'hui = tout de suite (null).</summary>
    private static DateTime? NormaliserDatePrevue(DateTime? date)
    {
        var aujourdhui = DateTime.UtcNow.Date;
        var d = date?.Date;
        if (d < aujourdhui)
            throw new BusinessRuleException("La date prévue est déjà passée.");
        if (d > aujourdhui.AddYears(1))
            throw new BusinessRuleException("La date prévue est trop lointaine (un an au plus).");
        return d == aujourdhui ? null : d;
    }

    private async Task<List<CommandeDto>> VersDtosAsync(List<Commande> commandes, CancellationToken ct)
    {
        var personnes = commandes.SelectMany(c => new[] { c.ClientId, c.LivreurId }).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var clients = await _db.Clients.AsNoTracking().Where(c => personnes.Contains(c.Id))
            .Select(c => new { c.Id, c.Nom, c.Telephone }).ToDictionaryAsync(c => c.Id, ct);
        var ventes = commandes.Where(c => c.VenteId != null).Select(c => c.VenteId!.Value).ToList();
        var tickets = await _db.Ventes.AsNoTracking().Where(v => ventes.Contains(v.Id))
            .Select(v => new { v.Id, v.NumeroTicket }).ToDictionaryAsync(v => v.Id, v => v.NumeroTicket, ct);

        return commandes.Select(c => new CommandeDto(
            c.Id, c.Numero, c.MagasinId, c.DateCommande, c.Statut,
            c.ClientId, c.ClientId is { } ci && clients.TryGetValue(ci, out var cl) ? cl.Nom : c.ClientNom,
            c.ClientId is { } ct2 && clients.TryGetValue(ct2, out var cl2) ? cl2.Telephone : null,
            c.Note,
            c.LivreurId, c.LivreurId is { } li && clients.TryGetValue(li, out var lv) ? lv.Nom : null,
            c.LieuLivraison, c.FraisLivraison, c.TotalEstime,
            c.VenteId, c.VenteId is { } vi ? tickets.GetValueOrDefault(vi) : null,
            c.DateCloture, c.MotifAnnulation,
            c.Lignes.OrderBy(l => l.Libelle).Select(l => new CommandeLigneDto(l.ProduitId, l.Libelle, l.Quantite, l.PrixUnitaireTTC)).ToList()
            , c.DatePrevue
        )).ToList();
    }

    /// <summary>
    /// Ce qu'il faut pour servir les commandes en attente : par article, quantité commandée (aujourd'hui ou en retard / plus tard),
    /// stock actuel et quantité manquante à produire ou acheter. Les services (sans stock) sont ignorés.
    /// </summary>
    public async Task<List<BesoinCommandeDto>> BesoinsAsync(Guid? magasinId, CancellationToken ct = default)
    {
        var aujourdhui = DateTime.UtcNow.Date;
        var lignes = await (from l in _db.CommandeLignes
                            join c in _db.Commandes on l.CommandeId equals c.Id
                            where (magasinId == null || c.MagasinId == magasinId) && c.Statut == StatutCommande.EnAttente
                            select new { l.ProduitId, l.Libelle, l.Quantite, CommandeId = c.Id, c.DatePrevue, c.MagasinId })
            .AsNoTracking().ToListAsync(ct);
        if (lignes.Count == 0) return [];

        var ids = lignes.Select(l => l.ProduitId).Distinct().ToList();
        var produits = await _db.Produits.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Libelle, p.Type }).ToDictionaryAsync(p => p.Id, ct);
        // Stock des seuls points de vente qui ont ces commandes (pas l'entrepôt ni les autres magasins)
        var magasins = lignes.Select(l => l.MagasinId).Distinct().ToList();
        var stocks = await _db.StocksProduits.AsNoTracking()
            .Where(s => magasins.Contains(s.MagasinId) && ids.Contains(s.ProduitId))
            .GroupBy(s => s.ProduitId).Select(g => new { g.Key, Total = g.Sum(s => s.Quantite) })
            .ToDictionaryAsync(s => s.Key, s => s.Total, ct);

        return lignes
            .Where(l => !produits.TryGetValue(l.ProduitId, out var p) || p.Type != TypeProduit.Service)
            .GroupBy(l => l.ProduitId)
            .Select(g =>
            {
                var maintenant = g.Where(l => l.DatePrevue is null || l.DatePrevue <= aujourdhui).Sum(l => l.Quantite);
                var plusTard = g.Where(l => l.DatePrevue > aujourdhui).Sum(l => l.Quantite);
                var stock = stocks.GetValueOrDefault(g.Key);
                return new BesoinCommandeDto(
                    g.Key, produits.TryGetValue(g.Key, out var p) ? p.Libelle : g.First().Libelle,
                    maintenant, plusTard, stock, Math.Max(0, maintenant + plusTard - Math.Max(0, stock)),
                    g.Min(l => l.DatePrevue ?? aujourdhui), g.Select(l => l.CommandeId).Distinct().Count());
            })
            .OrderByDescending(b => b.AProduire > 0).ThenBy(b => b.ProchaineDate).ThenBy(b => b.Libelle)
            .ToList();
    }

    /// <summary>Numéro continu par entreprise et par année (CMD-2026-000001), atomique comme celui des tickets.</summary>
    private async Task<string> ProchainNumeroAsync(int annee, CancellationToken ct)
    {
        const string sql = @"
IF NOT EXISTS (SELECT 1 FROM SequencesDocuments WITH (UPDLOCK, HOLDLOCK) WHERE TenantId = {0} AND Cle = {1} AND Annee = {2})
    INSERT INTO SequencesDocuments (Id, TenantId, Cle, Annee, DernierNumero) VALUES (NEWID(), {0}, {1}, {2}, 0);
UPDATE SequencesDocuments SET DernierNumero = DernierNumero + 1
OUTPUT INSERTED.DernierNumero AS Value
WHERE TenantId = {0} AND Cle = {1} AND Annee = {2};";

        var resultat = await _db.Database.SqlQueryRaw<long>(sql, _currentUser.TenantId, "COMMANDE", annee).ToListAsync(ct);
        return $"CMD-{annee}-{resultat.Single():D6}";
    }
}

/// <summary>
/// Quantités réservées par les commandes en attente d'un point de vente.
/// Une commande datée pour plus tard ne réserve rien avant sa date : le stock du jour reste vendable.
/// </summary>
public static class Reservations
{
    public static async Task<Dictionary<Guid, decimal>> ParProduitAsync(ICommerceDbContext db, Guid magasinId, Guid? exclureCommandeId,
                                                                        IReadOnlyCollection<Guid>? produitIds, CancellationToken ct)
    {
        var aujourdhui = DateTime.UtcNow.Date;
        var q = from l in db.CommandeLignes
                join c in db.Commandes on l.CommandeId equals c.Id
                where c.MagasinId == magasinId && c.Statut == StatutCommande.EnAttente
                      && (c.DatePrevue == null || c.DatePrevue <= aujourdhui)
                select new { l.ProduitId, l.Quantite, c.Id };
        if (exclureCommandeId is { } exclue) q = q.Where(x => x.Id != exclue);
        if (produitIds is not null) q = q.Where(x => produitIds.Contains(x.ProduitId));
        return await q.GroupBy(x => x.ProduitId)
            .Select(g => new { g.Key, Total = g.Sum(x => x.Quantite) })
            .ToDictionaryAsync(x => x.Key, x => x.Total, ct);
    }
}
