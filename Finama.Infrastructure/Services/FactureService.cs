using Microsoft.EntityFrameworkCore;
using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;

namespace Finama.Infrastructure.Services;

public interface IFactureService
{
    Task<FactureDetailDto> CreerAsync(CreerFactureRequest request, Guid utilisateurId);
    Task<FactureDetailDto> ObtenirAsync(Guid id);
    Task<PagedResult<FactureDetailDto>> ListerAsync(int page, int pageSize, bool inclureAnnulees = true);
    Task<byte[]> GenererPdfAsync(Guid id);

    // Brouillon et avoir
    Task<FactureDetailDto> ModifierBrouillonAsync(Guid id, CreerFactureRequest request);
    Task SupprimerBrouillonAsync(Guid id);
    Task<FactureDetailDto> EmettreAsync(Guid id);
    Task<FactureDetailDto> AnnulerParAvoirAsync(Guid id, string? motif);
    Task<(FactureDetailDto Nouvelle, Guid AvoirId)> CorrigerAsync(Guid id, CreerFactureRequest request);
}

public class FactureService : IFactureService
{
    private readonly AppDbContext _db;
    private readonly IFacturePdfService _pdfService;

    public FactureService(AppDbContext db, IFacturePdfService pdfService)
    {
        _db = db;
        _pdfService = pdfService;
    }

    public async Task<FactureDetailDto> CreerAsync(CreerFactureRequest request, Guid utilisateurId)
    {
        ControlerSaisie(request);

        var tiers = await _db.Tiers.FirstOrDefaultAsync(t => t.Id == request.TiersId)
            ?? throw new KeyNotFoundException("Tiers introuvable.");
        if (!tiers.TenantId.HasValue)
            throw new InvalidOperationException("Le tiers sélectionné n'est rattaché à aucune entreprise.");
        var tenantId = tiers.TenantId.Value;

        var tenant = await _db.Tenants.Include(t => t.Pays).IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Id == tenantId)
            ?? throw new KeyNotFoundException("Entreprise introuvable.");

        var type = request.Type == TypeFactureDto.Vente ? TypeFacture.Vente : TypeFacture.Achat;

        // Numérotation continue par entreprise, sous verrou (aucun doublon entre deux saisies simultanées).
        // Un brouillon n'a pas encore de numéro définitif : il le reçoit à l'émission.
        await using var tx = await _db.Database.BeginTransactionAsync();
        var numero = request.Brouillon ? NumeroBrouillon() : await ProchainNumeroLibreAsync(tenantId, Prefixe(type), request.DateFacture.Year);

        var facture = new Facture
        {
            TenantId = tenantId,
            Numero = numero,
            Type = type,
            Statut = request.Brouillon ? StatutFacture.Brouillon : StatutFacture.Emise,
            Devise = tenant.DeviseBase,
            MontantRegle = 0,
        };
        AppliquerSaisie(facture, request);

        _db.Factures.Add(facture);
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return await ObtenirAsync(facture.Id);
    }

    public async Task<FactureDetailDto> ModifierBrouillonAsync(Guid id, CreerFactureRequest request)
    {
        ControlerSaisie(request);
        var facture = await _db.Factures.Include(f => f.Lignes).FirstOrDefaultAsync(f => f.Id == id)
            ?? throw new KeyNotFoundException("Facture introuvable.");
        if (facture.Statut != StatutFacture.Brouillon)
            throw new InvalidOperationException("Seul un brouillon peut être modifié. Pour corriger une facture émise, annulez-la par un avoir.");
        if (!await _db.Tiers.AnyAsync(t => t.Id == request.TiersId))
            throw new KeyNotFoundException("Tiers introuvable.");

        // Les anciennes lignes sont remplacées par la nouvelle saisie
        _db.RemoveRange(facture.Lignes);
        facture.Lignes = [];
        facture.Type = request.Type == TypeFactureDto.Vente ? TypeFacture.Vente : TypeFacture.Achat;
        AppliquerSaisie(facture, request);
        // Nouvelles lignes (clé déjà générée) : ajoutées explicitement, sinon EF les prend pour des lignes existantes
        foreach (var l in facture.Lignes)
        {
            l.FactureId = facture.Id;
            _db.Entry(l).State = EntityState.Added;
        }
        facture.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();
        return await ObtenirAsync(facture.Id);
    }

    public async Task SupprimerBrouillonAsync(Guid id)
    {
        var facture = await _db.Factures.FirstOrDefaultAsync(f => f.Id == id)
            ?? throw new KeyNotFoundException("Facture introuvable.");
        if (facture.Statut != StatutFacture.Brouillon)
            throw new InvalidOperationException("Une facture émise ne peut pas être supprimée (numérotation continue). Annulez-la par un avoir.");

        facture.IsDeleted = true;
        facture.UpdatedAt = DateTime.UtcNow;

        // Brouillon issu d'un devis : le devis redevient « Accepté » et peut être facturé à nouveau
        if (facture.DevisId is Guid devisId)
        {
            var devis = await _db.Devis.FirstOrDefaultAsync(d => d.Id == devisId && d.FactureId == facture.Id);
            if (devis is not null)
            {
                devis.Statut = StatutDevis.Accepte;
                devis.FactureId = null;
                devis.FactureNumero = null;
                devis.UpdatedAt = DateTime.UtcNow;
            }
        }

        await _db.SaveChangesAsync();
    }

    public async Task<FactureDetailDto> EmettreAsync(Guid id)
    {
        var facture = await _db.Factures.Include(f => f.Lignes).FirstOrDefaultAsync(f => f.Id == id)
            ?? throw new KeyNotFoundException("Facture introuvable.");
        if (facture.Statut != StatutFacture.Brouillon)
            throw new InvalidOperationException("Cette facture est déjà émise.");
        if (!facture.Lignes.Any(l => !l.IsDeleted))
            throw new InvalidOperationException("La facture doit contenir au moins une ligne avant d'être émise.");

        await using var tx = await _db.Database.BeginTransactionAsync();
        // Un brouillon issu d'un devis a déjà son numéro définitif : on le garde
        if (facture.Numero.StartsWith("BROUILLON-", StringComparison.Ordinal))
            facture.Numero = await ProchainNumeroLibreAsync(facture.TenantId!.Value, Prefixe(facture.Type), facture.DateFacture.Year);
        facture.Statut = StatutFacture.Emise;
        facture.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return await ObtenirAsync(facture.Id);
    }

    /// <summary>
    /// Annule une facture émise : crée un avoir (mêmes lignes, numéro AV-/AA-) relié à la facture,
    /// qui passe au statut Annulée. La liaison comptable passe l'écriture inverse de l'avoir.
    /// </summary>
    public async Task<FactureDetailDto> AnnulerParAvoirAsync(Guid id, string? motif)
    {
        var facture = await ChargerAnnulableAsync(id);

        await using var tx = await _db.Database.BeginTransactionAsync();
        var avoir = await PreparerAvoirAsync(facture, $"Avoir annulant la facture {facture.Numero}" + (string.IsNullOrWhiteSpace(motif) ? "." : $" : {motif.Trim()}"));

        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return await ObtenirAsync(avoir.Id);
    }

    /// <summary>
    /// « Corriger » une facture émise, en une seule opération : avoir sur l'ancienne facture + nouvelle facture
    /// émise avec la saisie corrigée. Tout ou rien : si la nouvelle facture est refusée, l'ancienne reste intacte.
    /// </summary>
    public async Task<(FactureDetailDto Nouvelle, Guid AvoirId)> CorrigerAsync(Guid id, CreerFactureRequest request)
    {
        ControlerSaisie(request);
        var ancienne = await ChargerAnnulableAsync(id);
        if (!await _db.Tiers.AnyAsync(t => t.Id == request.TiersId))
            throw new KeyNotFoundException("Tiers introuvable.");

        await using var tx = await _db.Database.BeginTransactionAsync();

        var nouvelle = new Facture
        {
            TenantId = ancienne.TenantId,
            Type = ancienne.Type,
            Statut = StatutFacture.Emise,
            Devise = ancienne.Devise,
            MontantRegle = 0,
            RemplaceFactureId = ancienne.Id,
        };
        AppliquerSaisie(nouvelle, request);
        nouvelle.Numero = await ProchainNumeroLibreAsync(ancienne.TenantId!.Value, Prefixe(nouvelle.Type), nouvelle.DateFacture.Year);
        _db.Factures.Add(nouvelle);

        var avoir = await PreparerAvoirAsync(ancienne,
            $"Avoir annulant la facture {ancienne.Numero}, remplacée par la facture {nouvelle.Numero}.");

        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return (await ObtenirAsync(nouvelle.Id), avoir.Id);
    }

    /// <summary>Facture émise, sans règlement, pas encore annulée : seule une telle facture peut être annulée ou corrigée.</summary>
    private async Task<Facture> ChargerAnnulableAsync(Guid id)
    {
        var facture = await _db.Factures.Include(f => f.Lignes).FirstOrDefaultAsync(f => f.Id == id)
            ?? throw new KeyNotFoundException("Facture introuvable.");
        if (facture.Type is TypeFacture.AvoirVente or TypeFacture.AvoirAchat)
            throw new InvalidOperationException("Un avoir ne peut pas être annulé.");
        if (facture.Statut == StatutFacture.Brouillon)
            throw new InvalidOperationException("Un brouillon n'a pas besoin d'avoir : modifiez-le ou supprimez-le.");
        if (facture.Statut == StatutFacture.Annulee)
            throw new InvalidOperationException("Cette facture est déjà annulée.");
        if (facture.MontantRegle > 0)
            throw new InvalidOperationException("Cette facture a déjà reçu des règlements : elle ne peut pas être annulée ni corrigée.");
        return facture;
    }

    /// <summary>Ajoute l'avoir (mêmes lignes) et passe la facture à « Annulée ». Ne sauvegarde pas.</summary>
    private async Task<Facture> PreparerAvoirAsync(Facture facture, string notes)
    {
        var typeAvoir = facture.Type == TypeFacture.Vente ? TypeFacture.AvoirVente : TypeFacture.AvoirAchat;
        var aujourdHui = DateTime.Today;

        var avoir = new Facture
        {
            TenantId = facture.TenantId,
            Numero = await ProchainNumeroLibreAsync(facture.TenantId!.Value, Prefixe(typeAvoir), aujourdHui.Year),
            Type = typeAvoir,
            DateFacture = aujourdHui,
            Statut = StatutFacture.Emise,
            TiersId = facture.TiersId,
            Devise = facture.Devise,
            TotalHT = facture.TotalHT,
            TotalTVA = facture.TotalTVA,
            TotalTTC = facture.TotalTTC,
            MontantRegle = 0,
            FactureOrigineId = facture.Id,
            Notes = notes,
            Lignes = facture.Lignes.Where(l => !l.IsDeleted).Select(l => new LigneFacture
            {
                TenantId = facture.TenantId,
                Description = l.Description,
                Quantite = l.Quantite,
                PrixUnitaireHT = l.PrixUnitaireHT,
                TauxTVA = l.TauxTVA,
                CompteProduitsId = l.CompteProduitsId,
            }).ToList()
        };
        _db.Factures.Add(avoir);

        facture.Statut = StatutFacture.Annulee;
        facture.UpdatedAt = DateTime.UtcNow;
        return avoir;
    }

    private static string Prefixe(TypeFacture type) => type switch
    {
        TypeFacture.Vente => "FA",
        TypeFacture.Achat => "AC",
        TypeFacture.AvoirVente => "AV",
        _ => "AA"
    };

    private static string NumeroBrouillon() => $"BROUILLON-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private static void AppliquerSaisie(Facture facture, CreerFactureRequest request)
    {
        var lignes = request.Lignes.Select(l => new LigneFacture
        {
            TenantId = facture.TenantId,
            Description = l.Description.Trim(),
            Quantite = l.Quantite,
            PrixUnitaireHT = l.PrixUnitaireHT,
            TauxTVA = l.TauxTVA,
            CompteProduitsId = l.CompteProduitsId,
        }).ToList();

        var totalHT = Math.Round(lignes.Sum(l => l.MontantHT), 2);
        var totalTVA = Math.Round(lignes.Sum(l => l.MontantTVA), 2);

        facture.DateFacture = request.DateFacture;
        facture.DateEcheance = request.DateEcheance;
        facture.TiersId = request.TiersId;
        facture.TotalHT = totalHT;
        facture.TotalTVA = totalTVA;
        facture.TotalTTC = totalHT + totalTVA;
        facture.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        foreach (var l in lignes) facture.Lignes.Add(l);
    }

    /// <summary>Contrôles de saisie : messages clairs au lieu d'une erreur de base de données.</summary>
    private static void ControlerSaisie(CreerFactureRequest request)
    {
        if (request.Lignes is not { Count: > 0 })
            throw new ArgumentException("La facture doit contenir au moins une ligne.");
        foreach (var (l, i) in request.Lignes.Select((l, i) => (l, i + 1)))
        {
            if (string.IsNullOrWhiteSpace(l.Description)) throw new ArgumentException($"Ligne {i} : la désignation est obligatoire.");
            if (l.Quantite <= 0) throw new ArgumentException($"Ligne {i} : la quantité doit être supérieure à 0.");
            if (l.PrixUnitaireHT < 0) throw new ArgumentException($"Ligne {i} : le prix ne peut pas être négatif.");
            if (l.TauxTVA is < 0 or > 100) throw new ArgumentException($"Ligne {i} : taux de TVA invalide.");
        }
        if (request.DateEcheance.HasValue && request.DateEcheance.Value.Date < request.DateFacture.Date)
            throw new ArgumentException("L'échéance ne peut pas être antérieure à la date de la facture.");
    }

    /// <summary>
    /// FA-2026-000001 : compteur par entreprise et par année. Si le compteur est en retard sur les factures
    /// existantes (factures saisies avant sa mise en place, base de test reprise…), les numéros déjà pris sont sautés.
    /// </summary>
    private async Task<string> ProchainNumeroLibreAsync(Guid tenantId, string typePrefix, int annee)
    {
        while (true)
        {
            var seq = await _db.ProchainNumeroAsync(tenantId, $"FAC-{typePrefix}", annee);
            var numero = $"{typePrefix}-{annee}-{seq:D6}";
            var pris = await _db.Factures.IgnoreQueryFilters().AnyAsync(f => f.TenantId == tenantId && f.Numero == numero);
            if (!pris) return numero;
        }
    }

    public async Task<FactureDetailDto> ObtenirAsync(Guid id)
    {
        var facture = await _db.Factures
            .Include(f => f.Lignes)
            .Include(f => f.Tiers)
            .FirstOrDefaultAsync(f => f.Id == id)
            ?? throw new KeyNotFoundException("Facture introuvable.");

        var tenant = await _db.Tenants
            .Include(t => t.Pays)
            .IgnoreQueryFilters()
            .FirstAsync(t => t.Id == facture.TenantId);

        // Lien avoir ↔ facture annulée, affiché sur les deux documents
        var origine = facture.FactureOrigineId is { } oid
            ? await _db.Factures.Where(f => f.Id == oid).Select(f => f.Numero).FirstOrDefaultAsync()
            : null;
        var avoir = await _db.Factures.Where(f => f.FactureOrigineId == facture.Id)
            .Select(f => new { f.Id, f.Numero }).FirstOrDefaultAsync();

        // Lien correction : nouvelle facture ↔ ancienne facture remplacée
        var remplace = facture.RemplaceFactureId is { } rid
            ? await _db.Factures.Where(f => f.Id == rid).Select(f => f.Numero).FirstOrDefaultAsync()
            : null;
        var remplaceePar = await _db.Factures.Where(f => f.RemplaceFactureId == facture.Id)
            .Select(f => f.Numero).FirstOrDefaultAsync();

        return MapToDto(facture, tenant) with
        {
            FactureOrigineNumero = origine,
            AvoirId = avoir?.Id,
            AvoirNumero = avoir?.Numero,
            RemplaceNumero = remplace,
            RemplaceeParNumero = remplaceePar
        };
    }

    public async Task<PagedResult<FactureDetailDto>> ListerAsync(int page, int pageSize, bool inclureAnnulees = true)
    {
        // Liste courante : sans les factures annulées ni les avoirs (conservés, affichables à la demande)
        var requete = _db.Factures.AsQueryable();
        if (!inclureAnnulees)
            requete = requete.Where(f => f.Statut != StatutFacture.Annulee
                                        && f.Type != TypeFacture.AvoirVente && f.Type != TypeFacture.AvoirAchat);

        var total = await requete.CountAsync();
        var factures = await requete
            .Include(f => f.Lignes)
            .Include(f => f.Tiers)
            .OrderByDescending(f => f.Statut == StatutFacture.Brouillon)   // brouillons en tête : à terminer
            .ThenByDescending(f => f.DateFacture)
            .ThenByDescending(f => f.Numero)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        if (!factures.Any())
        {
            return new PagedResult<FactureDetailDto>(
                Items: new List<FactureDetailDto>(),
                Page: page,
                PageSize: pageSize,
                TotalItems: total,
                TotalPages: (int)Math.Ceiling(total / (double)pageSize));
        }

        var tenant = await _db.Tenants
            .Include(t => t.Pays)
            .IgnoreQueryFilters()
            .FirstAsync(t => t.Id == factures.First().TenantId);

        // Numéros liés (avoir, facture remplacée) pour les repères de la liste
        var ids = factures.Select(f => f.Id).ToList();
        var liesIds = factures.SelectMany(f => new[] { f.FactureOrigineId, f.RemplaceFactureId }).OfType<Guid>().ToList();
        var numeros = await _db.Factures.Where(f => liesIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Numero);
        var avoirs = await _db.Factures.Where(f => f.FactureOrigineId != null && ids.Contains(f.FactureOrigineId.Value))
            .Select(f => new { Origine = f.FactureOrigineId!.Value, f.Numero }).ToListAsync();
        var remplacantes = await _db.Factures.Where(f => f.RemplaceFactureId != null && ids.Contains(f.RemplaceFactureId.Value))
            .Select(f => new { Ancienne = f.RemplaceFactureId!.Value, f.Numero }).ToListAsync();

        return new PagedResult<FactureDetailDto>(
            Items: factures.Select(f => MapToDto(f, tenant) with
            {
                FactureOrigineNumero = f.FactureOrigineId is { } o ? numeros.GetValueOrDefault(o) : null,
                RemplaceNumero = f.RemplaceFactureId is { } r ? numeros.GetValueOrDefault(r) : null,
                AvoirNumero = avoirs.FirstOrDefault(a => a.Origine == f.Id)?.Numero,
                RemplaceeParNumero = remplacantes.FirstOrDefault(x => x.Ancienne == f.Id)?.Numero
            }).ToList(),
            Page: page,
            PageSize: pageSize,
            TotalItems: total,
            TotalPages: (int)Math.Ceiling(total / (double)pageSize));
    }

    public async Task<byte[]> GenererPdfAsync(Guid id)
    {
        var dto = await ObtenirAsync(id);
        return _pdfService.Generer(dto);
    }

    private static FactureDetailDto MapToDto(Facture f, Tenant tenant) => new(
        Id: f.Id, Numero: f.Numero, Type: f.Type.ToString(), Statut: f.Statut.ToString(),
        DateFacture: f.DateFacture, DateEcheance: f.DateEcheance, Devise: f.Devise,
        EntrepriseNom: tenant.Nom, EntrepriseAdresse: tenant.Adresse,
        EntrepriseTelephone: tenant.Telephone, EntrepriseEmail: tenant.Email,
        EntrepriseNumeroFiscal: tenant.NumeroFiscal, EntreprisePays: tenant.Pays.Nom,
        EntrepriseDeviseSymbole: tenant.Pays.DeviseSymbole,
        TiersNom: f.Tiers.Nom, TiersAdresse: f.Tiers.Adresse,
        TiersTelephone: f.Tiers.Telephone, TiersEmail: f.Tiers.Email,
        TiersNumeroFiscal: f.Tiers.NINEA, TiersCode: f.Tiers.Code,
        Lignes: f.Lignes.Select(l => new LigneFactureDetailDto(
            l.Description, l.Quantite, l.PrixUnitaireHT, l.TauxTVA,
            l.MontantHT, l.MontantTVA, l.MontantTTC, l.CompteProduitsId)).ToList(),
        TotalHT: f.TotalHT, TotalTVA: f.TotalTVA, TotalTTC: f.TotalTTC,
        MontantRegle: f.MontantRegle, Solde: f.Solde, Notes: f.Notes,
        EntrepriseBanqueNom: tenant.BanqueNom,
        EntrepriseBanqueBIC: tenant.BanqueBIC,
        TiersId: f.TiersId,
        FactureOrigineId: f.FactureOrigineId,
        EntrepriseBanqueTitulaire: tenant.BanqueTitulaire,
        EntrepriseBanqueSwift: tenant.BanqueSwift,
        EntrepriseMobileMoney: tenant.MobileMoney,
        DocumentEntete: tenant.Plan != PlanAbonnement.Trial ? tenant.DocumentEntete : null,
        DocumentPied: tenant.Plan != PlanAbonnement.Trial ? tenant.DocumentPied : null,
        DocumentCouleur: tenant.Plan != PlanAbonnement.Trial ? tenant.DocumentCouleur : null
    );
}