using System.Security.Claims;
using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Groupe;

/// <summary>Structure dont la personne connectée est gérant (administrateur actif).</summary>
public sealed record StructureGeree(Guid TenantId, string Nom, string Devise, string Pays, Guid UtilisateurId);

/// <summary>Règles communes aux fonctions « plusieurs structures » : qui est gérant de quoi.</summary>
public static class GroupeCommun
{
    public static Guid UtilisateurId(ClaimsPrincipal u)
        => Guid.TryParse(u.FindFirstValue(ClaimTypes.NameIdentifier) ?? u.FindFirstValue("sub"), out var id)
            ? id : throw new UnauthorizedAccessException("Session invalide.");

    public static Guid? TenantCourant(ClaimsPrincipal u)
        => Guid.TryParse(u.FindFirstValue("tenant_id"), out var t) ? t : null;

    /// <summary>
    /// Structures où la personne (comptes reliés par CompteId) est administrateur actif, structure active ou non.
    /// Sert de liste blanche : toute lecture hors du filtre multi-entreprises se limite à ces structures.
    /// </summary>
    public static async Task<List<StructureGeree>> StructuresGereesAsync(AppDbContext app, Guid utilisateurId, CancellationToken ct)
    {
        var moi = await app.Utilisateurs.IgnoreQueryFilters()
            .Where(u => u.Id == utilisateurId && u.EstActif && !u.IsDeleted)
            .Select(u => new { u.Id, u.CompteId })
            .FirstOrDefaultAsync(ct);
        if (moi is null) return [];

        var compte = moi.CompteId ?? moi.Id;
        return await app.Utilisateurs.IgnoreQueryFilters()
            .Where(u => (u.Id == compte || u.CompteId == compte) && u.EstActif && !u.IsDeleted
                        && u.Role == RoleUtilisateur.AdminTenant && u.TenantId != null
                        && u.Tenant != null && !u.Tenant.IsDeleted)
            .OrderBy(u => u.Tenant!.Nom)
            .Select(u => new StructureGeree(u.TenantId!.Value, u.Tenant!.Nom, u.Tenant.DeviseBase, u.Tenant.Pays.Nom, u.Id))
            .ToListAsync(ct);
    }

    /// <summary>Vérifie que la personne est gérant de la structure demandée et la renvoie.</summary>
    public static async Task<StructureGeree> ExigerGerantAsync(AppDbContext app, Guid utilisateurId, Guid tenantId, CancellationToken ct)
        => (await StructuresGereesAsync(app, utilisateurId, ct)).FirstOrDefault(s => s.TenantId == tenantId)
           ?? throw new UnauthorizedAccessException("Vous n'êtes pas gérant de cette structure.");
}

/// <summary>
/// Copie d'articles d'une structure vers la structure ouverte (catégories, codes-barres, fiche livre, photos).
/// Un article est « déjà présent » s'il a la même référence, un code-barres en commun ou le même nom.
/// Le stock n'est jamais copié : il arrive par une entrée de stock ou un transfert.
/// </summary>
public sealed class CopieurCatalogue
{
    private readonly ICommerceDbContext _db;
    private readonly Guid _cible;
    private Dictionary<string, Produit>? _parReference, _parNom;
    private readonly Dictionary<Guid, Produit> _parId = new();
    private Dictionary<string, Guid>? _parCode;
    private Dictionary<string, Categorie>? _categories;
    private Dictionary<string, Editeur>? _editeurs;
    private readonly HashSet<string> _codesPris = new(StringComparer.OrdinalIgnoreCase);

    public CopieurCatalogue(ICommerceDbContext db, Guid tenantCible)
    {
        _db = db;
        _cible = tenantCible;
    }

    private static string Cle(string? s) => (s ?? "").Trim().ToLowerInvariant();

    public async Task ChargerAsync(CancellationToken ct)
    {
        var produits = await _db.Produits.Include(p => p.CodesBarres).ToListAsync(ct);   // structure ouverte (filtre actif)
        _parReference = produits.GroupBy(p => Cle(p.Reference)).ToDictionary(g => g.Key, g => g.First());
        _parNom = produits.GroupBy(p => Cle(p.Libelle)).ToDictionary(g => g.Key, g => g.First());
        foreach (var p in produits) _parId[p.Id] = p;
        _parCode = produits.SelectMany(p => p.CodesBarres.Select(c => (c.Code, p.Id)))
            .GroupBy(x => Cle(x.Code)).ToDictionary(g => g.Key, g => g.First().Id);
        foreach (var c in _parCode.Keys) _codesPris.Add(c);
        var cats = await _db.Categories.ToListAsync(ct);
        _categories = cats.GroupBy(c => Cle(c.Libelle) + "|" + c.ParentId).ToDictionary(g => g.Key, g => g.First());
        _editeurs = (await _db.Editeurs.ToListAsync(ct)).GroupBy(e => Cle(e.Nom)).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>Article de la structure ouverte qui correspond à celui de l'autre structure, ou null.</summary>
    public Produit? Correspondant(string reference, string libelle, IEnumerable<string> codes)
    {
        if (_parReference!.TryGetValue(Cle(reference), out var p)) return p;
        foreach (var c in codes)
            if (_parCode!.TryGetValue(Cle(c), out var id) && _parId.TryGetValue(id, out var parCode)) return parCode;
        return _parNom!.TryGetValue(Cle(libelle), out var n) ? n : null;
    }

    /// <summary>Catégorie équivalente dans la structure ouverte (même nom, même parent), créée si besoin avec ses parents.</summary>
    private Categorie? CategorieCible(Guid? sourceId, IReadOnlyDictionary<Guid, Categorie> sources)
    {
        if (sourceId is not { } id || !sources.TryGetValue(id, out var src)) return null;
        var parent = CategorieCible(src.ParentId, sources);
        var cle = Cle(src.Libelle) + "|" + parent?.Id;
        if (_categories!.TryGetValue(cle, out var existante)) return existante;
        var nouvelle = new Categorie { TenantId = _cible, Libelle = src.Libelle, ParentId = parent?.Id, ChampsJson = src.ChampsJson };
        _db.Categories.Add(nouvelle);
        _categories[cle] = nouvelle;
        return nouvelle;
    }

    private Editeur EditeurCible(Editeur src)
    {
        if (_editeurs!.TryGetValue(Cle(src.Nom), out var e)) return e;
        var nouveau = new Editeur { TenantId = _cible, Nom = src.Nom, Contact = src.Contact, EstActif = src.EstActif };
        _db.Editeurs.Add(nouveau);
        _editeurs[Cle(src.Nom)] = nouveau;
        return nouveau;
    }

    /// <summary>Crée dans la structure ouverte la copie d'un article de l'autre structure (sans stock).</summary>
    public Produit Copier(Produit src, IReadOnlyDictionary<Guid, Categorie> categoriesSource, IEnumerable<ImageProduit> images)
    {
        var reference = src.Reference;
        for (var i = 2; _parReference!.ContainsKey(Cle(reference)); i++)
            reference = $"{src.Reference}-{i}"[..Math.Min(50, $"{src.Reference}-{i}".Length)];

        var p = new Produit
        {
            TenantId = _cible,
            Reference = reference,
            Libelle = src.Libelle,
            Description = src.Description,
            Type = src.Type,
            Unite = src.Unite,
            Categorie = CategorieCible(src.CategorieId, categoriesSource),
            PrixVenteTTC = src.PrixVenteTTC,
            TauxTva = src.TauxTva,
            PrixAchatMoyen = src.PrixAchatMoyen,
            DernierPrixAchat = src.DernierPrixAchat,
            SuiviLots = src.SuiviLots,
            JoursAlertePeremption = src.JoursAlertePeremption,
            SeuilReappro = src.SeuilReappro,
            QuantiteReappro = src.QuantiteReappro,
            EstActif = src.EstActif,
            HorsCaisse = src.HorsCaisse,
            AttributsJson = src.AttributsJson,
        };
        foreach (var c in src.CodesBarres)
        {
            if (!_codesPris.Add(Cle(c.Code))) continue;   // code déjà utilisé ici : on ne le reprend pas
            p.CodesBarres.Add(new CodeBarresProduit { TenantId = _cible, Code = c.Code, EstPrincipal = c.EstPrincipal });
        }
        if (src.Livre is { } l)
            p.Livre = new ProduitLivre
            {
                TenantId = _cible, Isbn = l.Isbn, Auteur = l.Auteur, Collection = l.Collection, AnneeEdition = l.AnneeEdition,
                Rayon = l.Rayon, Etagere = l.Etagere, RetournableEditeur = l.RetournableEditeur,
                Editeur = l.Editeur is null ? null : EditeurCible(l.Editeur),
            };
        _db.Produits.Add(p);
        foreach (var img in images)
            _db.ImagesProduits.Add(new ImageProduit { TenantId = _cible, ProduitId = p.Id, Contenu = img.Contenu, TypeMime = img.TypeMime, Taille = img.Taille });

        _parReference[Cle(p.Reference)] = p;
        _parId[p.Id] = p;
        _parNom!.TryAdd(Cle(p.Libelle), p);
        foreach (var c in p.CodesBarres) _parCode![Cle(c.Code)] = p.Id;
        return p;
    }
}
