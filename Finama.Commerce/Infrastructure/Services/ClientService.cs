using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Commerce.Core.DTOs;
using Finama.Core.Validation;
using Microsoft.EntityFrameworkCore;

namespace Finama.Commerce.Infrastructure.Services;

public interface IClientService
{
    Task<List<ClientDto>> RechercherAsync(string? recherche, CancellationToken ct = default, bool livreurs = false);
    /// <summary>Encaisse tout ou partie de la dette d'un client (ventes à crédit) : diminue sa créance.</summary>
    Task<ReglementCreditDto> EncaisserCreditAsync(Guid id, EncaisserCreditRequest request, CancellationToken ct = default);
    Task<ClientDetailDto?> ObtenirAsync(Guid id, CancellationToken ct = default);
    /// <summary>Ventes confiées à un livreur (ou à tous si null) sur une période (par défaut : les 30 derniers jours).</summary>
    Task<List<LivraisonDto>> LivraisonsAsync(Guid? livreurId, DateTime? du, DateTime? au, CancellationToken ct = default);
    Task<List<VersementLivreurDto>> VersementsLivreursAsync(Guid? livreurId, DateTime? du, DateTime? au, CancellationToken ct = default);
    Task<ClientDto> CreerAsync(SaveClientRequest request, CancellationToken ct = default);
    Task<ClientDto> ModifierAsync(Guid id, SaveClientRequest request, CancellationToken ct = default);
    Task<ClientDto> DefinirActifAsync(Guid id, bool actif, CancellationToken ct = default);
    /// <summary>Import d'un fichier clients : aperçu (confirmer = false) ou création des lignes valides.</summary>
    Task<ResultatImportDto> ImporterAsync(IReadOnlyList<LigneClientImport> lignes, List<string> colonnes, bool confirmer, CancellationToken ct = default);
}

public class ClientService : IClientService
{
    private readonly ICommerceDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly Finama.Infrastructure.Data.AppDbContext _app;

    public ClientService(ICommerceDbContext db, ICurrentUser currentUser, Finama.Infrastructure.Data.AppDbContext app)
    {
        _db = db;
        _currentUser = currentUser;
        _app = app;
    }

    public async Task<List<ClientDto>> RechercherAsync(string? recherche, CancellationToken ct = default, bool livreurs = false)
    {
        var q = _db.Clients.AsNoTracking().AsQueryable();
        if (livreurs) q = q.Where(c => c.EstLivreur);

        if (!string.IsNullOrWhiteSpace(recherche))
        {
            var r = recherche.Trim().ToLower();
            var rTel = r.Replace(" ", "");   // « 90 00 » trouve « +22890000001 » comme « 90 00 00 01 »
            q = q.Where(c => c.Nom.ToLower().Contains(r)
                             || c.Code.ToLower().Contains(r)
                             || (rTel.Length >= 3 && c.Telephone != null && c.Telephone.Replace(" ", "").Contains(rTel))
                             || (rTel.Length >= 3 && c.Telephone2 != null && c.Telephone2.Replace(" ", "").Contains(rTel)));
        }

        var liste = await q.OrderBy(c => c.Nom).Take(50).ToListAsync(ct);
        return liste.Select(Vers).ToList();
    }

    public async Task<ClientDetailDto?> ObtenirAsync(Guid id, CancellationToken ct = default)
    {
        var client = await _db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (client == null) return null;

        var ventes = _db.Ventes.AsNoTracking().Where(v => v.ClientId == id && v.Statut == StatutVente.Validee);

        var totalAchats = await ventes.SumAsync(v => (decimal?)v.TotalTTC, ct) ?? 0;

        var achats = await ventes
            .OrderByDescending(v => v.DateVente)
            .Take(20)
            .Select(v => new AchatClientDto(v.Id, v.NumeroTicket, v.DateVente, v.TotalTTC))
            .ToListAsync(ct);

        var fidelite = await _db.MouvementsFidelite.AsNoTracking()
            .Where(m => m.ClientId == id)
            .OrderByDescending(m => m.DateMouvement)
            .Take(20)
            .Select(m => new MouvementFideliteDto(m.Type, m.Points, m.SoldeApres, m.DateMouvement, m.Motif))
            .ToListAsync(ct);

        var reglements = await _db.ReglementsCredit.AsNoTracking()
            .Where(r => r.ClientId == id)
            .OrderByDescending(r => r.DateReglement)
            .Take(20)
            .Select(r => new ReglementCreditDto(r.Id, r.Montant, r.Mode, r.Reference, r.DateReglement, r.SoldeApres, r.Livraison))
            .ToListAsync(ct);

        return new ClientDetailDto(Vers(client), totalAchats, achats, fidelite, reglements);
    }

    public async Task<List<VersementLivreurDto>> VersementsLivreursAsync(Guid? livreurId, DateTime? du, DateTime? au, CancellationToken ct = default)
    {
        var fin = (au ?? DateTime.UtcNow).Date.AddDays(1);          // jour de fin inclus
        var debut = (du ?? fin.AddDays(-30)).Date;
        if (fin <= debut) throw new BusinessRuleException("La période choisie est invalide.");

        return await (from r in _db.ReglementsCredit.AsNoTracking()
                      join c in _db.Clients.AsNoTracking() on r.ClientId equals c.Id
                      where r.Livraison && (livreurId == null || r.ClientId == livreurId)
                            && r.DateReglement >= debut && r.DateReglement < fin
                      orderby r.DateReglement descending
                      select new VersementLivreurDto(r.Id, r.ClientId, c.Nom, r.Montant, r.Mode, r.Reference,
                                                     r.DateReglement, r.SoldeApres, r.UtilisateurId, null))
            .Take(1000)
            .ToListAsync(ct);
    }

    public async Task<List<LivraisonDto>> LivraisonsAsync(Guid? livreurId, DateTime? du, DateTime? au, CancellationToken ct = default)
    {
        if (livreurId is { } lid && !await _db.Clients.AnyAsync(c => c.Id == lid, ct))
            throw new NotFoundException("Livreur introuvable.");

        var fin = (au ?? DateTime.UtcNow).Date.AddDays(1);          // jour de fin inclus
        var debut = (du ?? fin.AddDays(-30)).Date;
        if (fin <= debut) throw new BusinessRuleException("La période choisie est invalide.");

        var ventes = await _db.Ventes.AsNoTracking()
            .Where(v => v.LivreurId != null && (livreurId == null || v.LivreurId == livreurId) && v.DateVente >= debut && v.DateVente < fin)
            .OrderByDescending(v => v.DateVente)
            .Take(1000)
            .Select(v => new
            {
                v.Id, v.NumeroTicket, v.DateVente, v.Statut, v.ClientId, v.LivreurId, v.LieuLivraison, v.TotalTTC, v.FraisLivraison,
                Credit = v.Paiements.Where(p => p.Mode == ModePaiement.Credit).Sum(p => p.Montant)
            })
            .ToListAsync(ct);

        var ids = ventes.Where(v => v.ClientId.HasValue).Select(v => v.ClientId!.Value)
            .Concat(ventes.Select(v => v.LivreurId!.Value)).Distinct().ToList();
        var clients = await _db.Clients.AsNoTracking().Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => new { c.Nom, c.Telephone }, ct);

        return ventes.Select(v =>
        {
            var c = v.ClientId is { } cid && clients.TryGetValue(cid, out var x) ? x : null;
            var l = clients.TryGetValue(v.LivreurId!.Value, out var y) ? y : null;
            return new LivraisonDto(v.Id, v.NumeroTicket, v.DateVente, v.Statut, c?.Nom, c?.Telephone, v.LieuLivraison,
                                    v.TotalTTC, v.FraisLivraison, v.Credit, v.LivreurId, l?.Nom);
        }).ToList();
    }

    public async Task<ReglementCreditDto> EncaisserCreditAsync(Guid id, EncaisserCreditRequest request, CancellationToken ct = default)
    {
        if (request.Mode is not (ModePaiement.Especes or ModePaiement.Carte or ModePaiement.MobileMoney))
            throw new BusinessRuleException("Mode de règlement invalide : espèces, carte / banque ou Mobile Money.");
        var montant = Math.Round(request.Montant, 2);
        if (montant <= 0) throw new BusinessRuleException("Le montant encaissé doit être supérieur à zéro.");
        var reference = string.IsNullOrWhiteSpace(request.Reference) ? null : request.Reference.Trim();
        if (reference is { Length: > 100 }) throw new BusinessRuleException("Référence : 100 caractères au maximum.");

        // Rejoué si une caisse vend au même client au même instant (RowVersion)
        return await _db.ExecuterAsync(async () =>
        {
            var client = await _db.Clients.FirstOrDefaultAsync(c => c.Id == id, ct)
                ?? throw new NotFoundException("Client introuvable.");
            // Livreur : l'argent des livraisons et son crédit personnel sont deux dettes distinctes
            var livraison = request.Livraison ?? (client.EstLivreur && client.SoldeLivreur > 0);
            var du = livraison ? client.SoldeLivreur : client.SoldeCredit;
            var quoi = livraison ? "au titre des livraisons" : "à crédit";
            if (du <= 0)
                throw new BusinessRuleException($"{client.Nom} ne doit rien {quoi}.");
            if (montant > du)
                throw new BusinessRuleException($"Le montant dépasse ce que doit {client.Nom} {quoi} ({du:N0}).");

            if (livraison) client.SoldeLivreur -= montant;
            else client.SoldeCredit -= montant;
            var reglement = new ReglementCredit
            {
                TenantId = _currentUser.TenantId,
                ClientId = client.Id,
                Montant = montant,
                Mode = request.Mode,
                Reference = reference,
                DateReglement = DateTime.UtcNow,
                SoldeApres = livraison ? client.SoldeLivreur : client.SoldeCredit,
                UtilisateurId = _currentUser.UserId,
                Livraison = livraison
            };
            _db.ReglementsCredit.Add(reglement);
            await _db.SaveChangesAsync(ct);

            return new ReglementCreditDto(reglement.Id, reglement.Montant, reglement.Mode, reglement.Reference, reglement.DateReglement, reglement.SoldeApres, reglement.Livraison);
        }, ct);
    }

    public async Task<ClientDto> CreerAsync(SaveClientRequest request, CancellationToken ct = default)
    {
        var pays = await PaysAsync(ct);
        var v = Valider(request, pays);
        var tel = v.Telephone;

        var formes = tel is null ? new List<string>() : ValidationContact.FormesTelephone(tel, pays).ToList();   // anciennes saisies sans indicatif
        if (tel != null && await _db.Clients.AnyAsync(c => c.Telephone != null && formes.Contains(c.Telephone), ct))
            throw new BusinessRuleException("Un client avec ce numéro de téléphone existe déjà.");

        var numero = await _db.Clients.CountAsync(ct) + 1;
        string code;
        do
        {
            code = $"CLI-{numero++:D5}";
        } while (await _db.Clients.AnyAsync(c => c.Code == code, ct));

        var client = new Client
        {
            TenantId = _currentUser.TenantId,
            Code = code,
            Nom = v.Nom,
            Type = request.Type,
            Telephone = tel,
            Telephone2 = v.Telephone2,
            Email = v.Email,
            Adresse = v.Adresse,
            Canal = v.Canal,
            Commentaire = v.Commentaire,
            Nif = v.Nif,
            PlafondCredit = v.Plafond,
            EstLivreur = request.EstLivreur,
            PlafondLivreur = request.EstLivreur ? v.PlafondLivreur : 0,
            DateCreation = DateTime.UtcNow,
            EstActif = true
        };

        _db.Clients.Add(client);
        await _db.SaveChangesAsync(ct);
        return Vers(client);
    }

    public async Task<ClientDto> ModifierAsync(Guid id, SaveClientRequest request, CancellationToken ct = default)
    {
        var pays = await PaysAsync(ct);
        var v = Valider(request, pays);
        var client = await _db.Clients.FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException("Client introuvable.");

        var tel = v.Telephone;
        var formes = tel is null ? new List<string>() : ValidationContact.FormesTelephone(tel, pays).ToList();
        if (tel != null && await _db.Clients.AnyAsync(c => c.Telephone != null && formes.Contains(c.Telephone) && c.Id != id, ct))
            throw new BusinessRuleException("Un autre client utilise déjà ce numéro de téléphone.");

        if (v.Plafond < client.SoldeCredit && v.Plafond > 0)
            throw new BusinessRuleException($"Le plafond ne peut pas être inférieur à la créance en cours ({client.SoldeCredit:N0}).");
        if (!request.EstLivreur && client.SoldeLivreur > 0)
            throw new BusinessRuleException($"{client.Nom} doit encore {client.SoldeLivreur:N0} au titre des livraisons : encaissez-le avant de retirer « livreur ».");
        if (request.EstLivreur && v.PlafondLivreur < client.SoldeLivreur && v.PlafondLivreur > 0)
            throw new BusinessRuleException($"Le plafond des livraisons ne peut pas être inférieur à ce qu'il doit déjà ({client.SoldeLivreur:N0}).");

        client.Nom = v.Nom;
        client.Type = request.Type;
        client.Telephone = tel;
        client.Telephone2 = v.Telephone2;
        client.Email = v.Email;
        client.Adresse = v.Adresse;
        client.Canal = v.Canal;
        client.Commentaire = v.Commentaire;
        client.Nif = v.Nif;
        client.PlafondCredit = v.Plafond;
        client.EstLivreur = request.EstLivreur;
        client.PlafondLivreur = request.EstLivreur ? v.PlafondLivreur : 0;

        await _db.SaveChangesAsync(ct);
        return Vers(client);
    }

    public async Task<ClientDto> DefinirActifAsync(Guid id, bool actif, CancellationToken ct = default)
    {
        var client = await _db.Clients.FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException("Client introuvable.");

        client.EstActif = actif;
        await _db.SaveChangesAsync(ct);
        return Vers(client);
    }

    public async Task<ResultatImportDto> ImporterAsync(IReadOnlyList<LigneClientImport> lignes, List<string> colonnes, bool confirmer, CancellationToken ct = default)
    {
        // Déjà dans Finama : même téléphone, ou même nom pour un client sans téléphone
        // Numéros comparés au format international : « 0747393879 » et « +2250747393879 » sont le même client
        var pays = await PaysAsync(ct);
        var existants = (await _db.Clients.Select(c => new { c.Id, c.Telephone, c.Telephone2, c.Nom }).ToListAsync(ct))
            .Select(c => new { c.Id, Telephone = ValidationContact.AvecIndicatif(c.Telephone, pays), c.Telephone2, c.Nom }).ToList();
        var telephones = existants.Where(c => c.Telephone != null).Select(c => c.Telephone!).ToHashSet();
        // Client déjà importé sans 2e numéro : un nouvel import peut le compléter
        var sansTel2 = existants.Where(c => c.Telephone != null && c.Telephone2 == null)
                                .GroupBy(c => c.Telephone!).ToDictionary(g => g.Key, g => g.First().Id);
        var aCompleter = new Dictionary<Guid, string>();
        var noms = existants.Select(c => c.Nom.Trim().ToLowerInvariant()).ToHashSet();
        var telsFichier = new HashSet<string>();
        var nomsFichier = new HashSet<string>();
        var premiereLigne = new Dictionary<string, (int Index, int Ligne)>();   // client du fichier → sa 1re ligne (index dans aCreer)

        var resultat = new List<LigneImportDto>();
        var aCreer = new List<(int Index, ClientValide V)>();

        foreach (var l in lignes)
        {
            // Deux numéros dans la même case (« 90 00 00 00 / 91 00 00 00 ») : le second devient le Téléphone 2
            var (tel1, tel2) = SeparerTelephones(l.Telephone, l.Telephone2);
            var details = string.Join(" · ", new[] { tel1, tel2, l.Canal, l.Adresse }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()));
            ClientValide v;
            try
            {
                v = Valider(new SaveClientRequest(l.Nom ?? "", TypeClient.Particulier, tel1, l.Email, l.Adresse, null, 0,
                    Canal: l.Canal, Commentaire: l.Commentaire, Telephone2: tel2), pays);
            }
            catch (BusinessRuleException ex)
            {
                resultat.Add(new LigneImportDto(l.Ligne, "erreur", l.Nom?.Trim() ?? "(sans nom)", details, ex.Message));
                continue;
            }

            var nom = v.Nom.ToLowerInvariant();
            var cleTel = ValidationContact.AvecIndicatif(v.Telephone, pays);   // « 0747… » et « +2250747… » : même numéro
            string? doublon = null;
            if (v.Telephone != null)
            {
                if (telephones.Contains(cleTel!))
                {
                    if (v.Telephone2 != null && sansTel2.TryGetValue(cleTel!, out var idExistant) && aCompleter.TryAdd(idExistant, v.Telephone2))
                        doublon = confirmer ? "Déjà dans vos clients : 2e numéro ajouté." : "Déjà dans vos clients : le 2e numéro sera ajouté.";
                    else
                        doublon = "Déjà dans vos clients (même téléphone) : ignoré.";
                }
                else if (!telsFichier.Add(cleTel!)) doublon = Regrouper("t:" + cleTel, v);
            }
            else
            {
                if (noms.Contains(nom)) doublon = "Un client porte déjà ce nom (sans téléphone pour vérifier) : ignoré.";
                else if (!nomsFichier.Add(nom)) doublon = Regrouper("n:" + nom, v);
            }

            if (doublon != null)
            {
                resultat.Add(new LigneImportDto(l.Ligne, confirmer ? "ignore" : "doublon", v.Nom, details, doublon));
                continue;
            }

            premiereLigne[cleTel != null ? "t:" + cleTel : "n:" + nom] = (aCreer.Count, l.Ligne);
            aCreer.Add((resultat.Count, v));
            resultat.Add(new LigneImportDto(l.Ligne, confirmer ? "cree" : "ok", v.Nom, details, null));
        }

        // Même client sur plusieurs lignes (une ligne par produit, nom fusionné…) : une seule fiche, complétée
        // par les lignes suivantes (adresse, 2e numéro, commentaire manquants).
        string Regrouper(string cle, ClientValide suite)
        {
            if (!premiereLigne.TryGetValue(cle, out var p)) return "Ce client apparaît plus haut dans le fichier : ignoré.";
            var (index, premier) = aCreer[p.Index];
            var commentaires = new[] { premier.Commentaire, suite.Commentaire }.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList();
            var commentaire = commentaires.Count == 0 ? null : string.Join(" ; ", commentaires);
            if (commentaire?.Length > 500) commentaire = premier.Commentaire;
            aCreer[p.Index] = (index, premier with
            {
                Adresse = premier.Adresse ?? suite.Adresse,
                Telephone2 = premier.Telephone2 ?? (suite.Telephone2 != premier.Telephone ? suite.Telephone2 : null),
                Email = premier.Email ?? suite.Email,
                Commentaire = commentaire,
            });
            return $"Même client que la ligne {p.Ligne} : regroupé avec elle.";
        }

        var nbErreurs = resultat.Count(r => r.Statut == "erreur");
        var nbExistants = resultat.Count(r => r.Statut is "doublon" or "ignore");

        if (confirmer && aCompleter.Count > 0)
        {
            var ids = aCompleter.Keys.ToList();
            foreach (var c in await _db.Clients.Where(c => ids.Contains(c.Id)).ToListAsync(ct))
                c.Telephone2 ??= aCompleter[c.Id];
            if (aCreer.Count == 0) await _db.SaveChangesAsync(ct);
        }

        if (confirmer && aCreer.Count > 0)
        {
            var codes = (await _db.Clients.Select(c => c.Code).ToListAsync(ct)).ToHashSet();
            var numero = codes.Count + 1;
            var maintenant = DateTime.UtcNow;
            foreach (var (_, v) in aCreer)
            {
                string code;
                do { code = $"CLI-{numero++:D5}"; } while (codes.Contains(code));
                codes.Add(code);
                _db.Clients.Add(new Client
                {
                    TenantId = _currentUser.TenantId,
                    Code = code,
                    Nom = v.Nom,
                    Type = TypeClient.Particulier,
                    Telephone = v.Telephone,
                    Telephone2 = v.Telephone2,
                    Email = v.Email,
                    Adresse = v.Adresse,
                    Canal = v.Canal,
                    Commentaire = v.Commentaire,
                    DateCreation = maintenant,
                    EstActif = true
                });
            }
            await _db.SaveChangesAsync(ct);
        }

        return new ResultatImportDto(confirmer, resultat.Count, aCreer.Count, nbExistants, nbErreurs, confirmer ? aCreer.Count : 0,
            colonnes, resultat);
    }

    private sealed record ClientValide(string Nom, string? Telephone, string? Email, string? Adresse, string? Nif, decimal Plafond, decimal PlafondLivreur, string? Canal, string? Commentaire, string? Telephone2);

    /// <summary>Case « Téléphone » avec deux numéros séparés par / ; , | ou « et » : le second va en Téléphone 2 (si la colonne est vide).</summary>
    private static (string? Tel1, string? Tel2) SeparerTelephones(string? telephone, string? telephone2)
    {
        if (string.IsNullOrWhiteSpace(telephone) || !string.IsNullOrWhiteSpace(telephone2))
            return (telephone, telephone2);
        var morceaux = System.Text.RegularExpressions.Regex.Split(telephone, @"\s*(?:[/;,|]|\bet\b|\bou\b)\s*")
                                                         .Where(m => !string.IsNullOrWhiteSpace(m)).ToArray();
        return morceaux.Length == 2 ? (morceaux[0], morceaux[1]) : (telephone, telephone2);
    }

    /// <summary>Contrôle et normalise toutes les zones (téléphone E.164, e-mail, longueurs, plafond).</summary>
    /// <summary>Pays de l'entreprise (code ISO) : sert à ajouter l'indicatif aux numéros saisis sans.</summary>
    private Task<string?> PaysAsync(CancellationToken ct)
        => _app.Tenants.IgnoreQueryFilters().Where(t => t.Id == _currentUser.TenantId).Select(t => (string?)t.Pays.CodeISO).FirstOrDefaultAsync(ct);

    private static ClientValide Valider(SaveClientRequest r, string? pays)
    {
        try
        {
            return new ClientValide(
                ValidationContact.Nom(r.Nom, "Nom du client"),
                ValidationContact.Telephone(r.Telephone),
                ValidationContact.Email(r.Email),
                ValidationContact.Texte(r.Adresse, ValidationContact.AdresseMax, "Adresse"),
                ValidationContact.Nif(r.Nif),
                ValidationContact.MontantPositif(r.PlafondCredit, "Plafond de crédit"),
                ValidationContact.MontantPositif(r.PlafondLivreur, "Plafond des livraisons"),
                ValidationContact.Texte(r.Canal, 30, "Canal"),
                ValidationContact.Texte(r.Commentaire, 500, "Commentaire"),
                DeuxiemeNumero(r.Telephone, r.Telephone2, pays));
        }
        catch (ArgumentException ex)
        {
            throw new BusinessRuleException(ex.Message);
        }
    }

    /// <summary>Téléphone 2 validé comme le premier ; identique au premier = inutile, on ne le garde pas.</summary>
    private static string? DeuxiemeNumero(string? telephone, string? telephone2, string? pays)
    {
        var t2 = ValidationContact.Telephone(telephone2, "Téléphone 2");
        return t2 != null && ValidationContact.AvecIndicatif(t2, pays) == ValidationContact.AvecIndicatif(ValidationContact.Telephone(telephone), pays) ? null : t2;
    }

    private static string? Nettoyer(string? valeur) => string.IsNullOrWhiteSpace(valeur) ? null : valeur.Trim();

    private static ClientDto Vers(Client c) => new(
        c.Id, c.Code, c.Nom, c.Type, c.Telephone, c.Email, c.Adresse, c.Nif,
        c.PlafondCredit, c.SoldeCredit, c.PointsFidelite, c.EstActif, c.EstLivreur, c.SoldeLivreur, c.PlafondLivreur, c.Canal, c.Commentaire, c.Telephone2);
}
