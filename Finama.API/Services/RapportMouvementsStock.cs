using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Commerce.Core.DTOs;
using Finama.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>
/// Entrées et sorties de stock d'une période (journal des mouvements), avec la valeur au coût.
/// Partagé par la page « Mouvements de stock » et son export Excel.
/// </summary>
public static class RapportMouvementsStock
{
    public const int JoursMax = 31;
    public const int LignesMax = 5000;

    public static string Libelle(TypeMouvement t) => t switch
    {
        TypeMouvement.EntreeInitiale => "Stock initial",
        TypeMouvement.EntreeAchat => "Réception / achat",
        TypeMouvement.EntreeRetourClient => "Retour client (ticket annulé)",
        TypeMouvement.EntreeAjustement => "Ajustement (+)",
        TypeMouvement.EntreeTransfert => "Transfert reçu",
        TypeMouvement.SortieVente => "Vente",
        TypeMouvement.SortieRetourFournisseur => "Retour fournisseur",
        TypeMouvement.SortieCasse => "Casse / perte",
        TypeMouvement.SortiePeremption => "Péremption",
        TypeMouvement.SortieAjustement => "Ajustement (−)",
        TypeMouvement.SortieTransfert => "Transfert envoyé",
        TypeMouvement.SortiePilonnage => "Destruction",
        TypeMouvement.SortieMarketing => "Testeur / marketing",
        _ => t.ToString()
    };

    public static bool EstEntree(TypeMouvement t) => (int)t < 10;

    /// <summary>Lève ArgumentException (message clair) si la période est invalide.</summary>
    public static async Task<MouvementsStockDto> ObtenirAsync(ICommerceDbContext commerce, AppDbContext db,
        DateOnly debut, DateOnly fin, Guid? magasinId, CancellationToken ct = default)
    {
        if (debut > fin) throw new ArgumentException("La date de début doit précéder la date de fin.");
        if (fin.DayNumber - debut.DayNumber >= JoursMax) throw new ArgumentException($"Période trop longue : {JoursMax} jours au maximum.");

        var depuis = debut.ToDateTime(TimeOnly.MinValue);       // heure de Lomé = UTC
        var jusqua = fin.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var requete = commerce.Mouvements.AsNoTracking().Where(m => m.DateMouvement >= depuis && m.DateMouvement < jusqua);
        string? nomMagasin = null;
        if (magasinId is { } mid && mid != Guid.Empty)
        {
            requete = requete.Where(m => m.MagasinId == mid);
            nomMagasin = await commerce.Magasins.Where(m => m.Id == mid).Select(m => m.Nom).FirstOrDefaultAsync(ct);
        }

        // Totaux sur toute la période (même si le détail est tronqué)
        var parType = await requete
            .GroupBy(m => m.Type)
            .Select(g => new { Type = g.Key, Nb = g.Count(), Qte = g.Sum(m => m.Quantite), Valeur = g.Sum(m => m.Quantite * (m.CoutUnitaire ?? 0)), SansCout = g.Count(m => m.CoutUnitaire == null) })
            .ToListAsync(ct);

        var mouvements = await requete
            .OrderByDescending(m => m.DateMouvement)
            .Take(LignesMax + 1)
            .Select(m => new { m.DateMouvement, m.MagasinId, m.ProduitId, m.Type, m.Quantite, m.CoutUnitaire, m.StockApres, m.Motif, m.DocumentType, m.DocumentId, m.UtilisateurId })
            .ToListAsync(ct);
        var tronque = mouvements.Count > LignesMax;
        if (tronque) mouvements.RemoveAt(mouvements.Count - 1);

        // Libellés : articles (avec le coût moyen pour les mouvements sans coût), magasins, tickets, utilisateurs
        var idsProduits = mouvements.Select(m => m.ProduitId).Distinct().ToList();
        var produits = await commerce.Produits.AsNoTracking().Where(p => idsProduits.Contains(p.Id))
            .Select(p => new { p.Id, p.Libelle, p.Reference, p.PrixAchatMoyen }).ToDictionaryAsync(p => p.Id, ct);
        var magasins = await commerce.Magasins.AsNoTracking().Select(m => new { m.Id, m.Nom }).ToDictionaryAsync(m => m.Id, m => m.Nom, ct);
        var idsVentes = mouvements.Where(m => m.DocumentId != null && (m.DocumentType == "VENTE" || m.DocumentType == "ANNULATION"))
            .Select(m => m.DocumentId!.Value).Distinct().ToList();
        var tickets = await commerce.Ventes.AsNoTracking().Where(v => idsVentes.Contains(v.Id))
            .Select(v => new { v.Id, v.NumeroTicket }).ToDictionaryAsync(v => v.Id, v => v.NumeroTicket, ct);
        var idsUtilisateurs = mouvements.Where(m => m.UtilisateurId != null).Select(m => m.UtilisateurId!.Value).Distinct().ToList();
        var utilisateurs = await db.Utilisateurs.IgnoreQueryFilters().AsNoTracking().Where(u => idsUtilisateurs.Contains(u.Id))
            .Select(u => new { u.Id, u.Prenom, u.Nom }).ToDictionaryAsync(u => u.Id, u => $"{u.Prenom} {u.Nom}".Trim(), ct);

        var lignes = mouvements.Select(m =>
        {
            produits.TryGetValue(m.ProduitId, out var p);
            var cout = Math.Round(m.CoutUnitaire ?? p?.PrixAchatMoyen ?? 0, 2);
            var qte = Math.Abs(m.Quantite);
            var detail = m.DocumentType == "VENTE" && m.DocumentId is { } vid && tickets.TryGetValue(vid, out var num)
                ? $"Ticket {num}"
                : m.Motif;
            return new MouvementStockLigneDto(m.DateMouvement, magasins.GetValueOrDefault(m.MagasinId) ?? "", p?.Libelle ?? "Article supprimé", p?.Reference,
                (int)m.Type, Libelle(m.Type), EstEntree(m.Type) ? "E" : "S",
                qte, cout, Math.Round(qte * cout, 0), m.StockApres, detail,
                m.UtilisateurId is { } uid ? utilisateurs.GetValueOrDefault(uid) : null);
        }).ToList();

        // Totaux : depuis le détail (coût enregistré, sinon coût moyen actuel) ; si le détail est tronqué, depuis la base (coût enregistré)
        var totaux = (tronque
                ? parType.Select(t => new MouvementStockTotalDto((int)t.Type, Libelle(t.Type), EstEntree(t.Type) ? "E" : "S", t.Nb, Math.Abs(t.Qte), Math.Round(Math.Abs(t.Valeur), 0)))
                : lignes.GroupBy(l => (l.Type, l.TypeLibelle, l.Sens))
                    .Select(g => new MouvementStockTotalDto(g.Key.Type, g.Key.TypeLibelle, g.Key.Sens, g.Count(), g.Sum(l => l.Quantite), g.Sum(l => l.Valeur))))
            .OrderBy(t => t.Sens == "E" ? 0 : 1).ThenByDescending(t => t.Valeur)
            .ToList();

        return new MouvementsStockDto(debut, fin, nomMagasin,
            totaux.Where(t => t.Sens == "E").Sum(t => t.Quantite), totaux.Where(t => t.Sens == "E").Sum(t => t.Valeur),
            totaux.Where(t => t.Sens == "S").Sum(t => t.Quantite), totaux.Where(t => t.Sens == "S").Sum(t => t.Valeur),
            totaux, lignes, tronque);
    }
}
