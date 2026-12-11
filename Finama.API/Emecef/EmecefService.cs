using System.Security.Cryptography;
using System.Text;
using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Commerce.Core.DTOs;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Finama.API.Emecef;

/// <summary>Disponible : la structure est au Bénin (e-MECeF est le système de la DGI du Bénin uniquement).</summary>
public record ParametresEmecefDto(bool Actif, string? Ifu, bool JetonConfigure, bool ModeTest, bool RegimeTps, bool Disponible = true);
/// <summary>Jeton : null = garder celui enregistré ; "" = l'effacer.</summary>
public record EnregistrerEmecefRequest(bool Actif, string? Ifu, string? Jeton, bool ModeTest, bool RegimeTps);
public record TestEmecefDto(bool Ok, string Message, string? Ifu, string? Nim, DateTime? JetonValideJusquau);
public record TicketEmecefEnErreurDto(Guid VenteId, string NumeroTicket, DateTime DateVente, decimal TotalTTC, string TypeFacture, string? Erreur, int Tentatives);

/// <summary>
/// Facture normalisée e-MECeF (Bénin) pour les tickets de caisse.
/// Le ticket est d'abord enregistré dans Finama, puis envoyé à la DGI : si la DGI est injoignable,
/// la vente n'est jamais bloquée, le ticket reste « à renvoyer » et le gérant le renvoie plus tard.
/// </summary>
public sealed class EmecefService
{
    private readonly ICommerceDbContext _commerce;
    private readonly AppDbContext _db;
    private readonly EmecefClient _client;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<EmecefService> _log;
    private readonly byte[] _cle;

    public EmecefService(ICommerceDbContext commerce, AppDbContext db, EmecefClient client, ICurrentUser currentUser, IConfiguration config,
                         IOptions<JwtSettings> jwt, ILogger<EmecefService> log)
    {
        _commerce = commerce;
        _db = db;
        _client = client;
        _currentUser = currentUser;
        _log = log;
        var secret = config["Emecef:CleChiffrement"] is { Length: >= 16 } c ? c : jwt.Value.SecretKey;
        _cle = SHA256.HashData(Encoding.UTF8.GetBytes("emecef:" + secret));
    }

    // ─── Réglages ─────────────────────────────────────────────────────────────

    public async Task<ParametresEmecefDto> ParametresAsync(CancellationToken ct)
    {
        var p = await _commerce.ParametresOuDefautAsync(ct);
        return new(p.EmecefActif, p.EmecefIfu, !string.IsNullOrEmpty(p.EmecefJetonChiffre), p.EmecefModeTest, p.EmecefRegimeTps,
            await EstAuBeninAsync(ct));
    }

    public async Task<ParametresEmecefDto> EnregistrerAsync(EnregistrerEmecefRequest r, CancellationToken ct)
    {
        var ifu = new string((r.Ifu ?? "").Where(char.IsDigit).ToArray());
        if (r.Actif && !await EstAuBeninAsync(ct))
            throw new BusinessRuleException("La facture normalisée e-MECeF concerne uniquement les entreprises au Bénin.");
        if (r.Actif && ifu.Length != 13)
            throw new BusinessRuleException("L'IFU doit contenir 13 chiffres.");

        // Lecture suivie (ParametresOuDefautAsync est en lecture seule) : crée la ligne si l'entreprise n'en a pas encore
        var p = await _commerce.Parametres.FirstOrDefaultAsync(ct);
        if (p is null)
        {
            p = new ParametresCommerce();
            _commerce.Parametres.Add(p);
        }
        if (r.Jeton is not null)
            p.EmecefJetonChiffre = string.IsNullOrWhiteSpace(r.Jeton) ? null : Chiffrer(r.Jeton.Trim());
        if (r.Actif && string.IsNullOrEmpty(p.EmecefJetonChiffre))
            throw new BusinessRuleException("Collez le jeton e-MECeF donné par la DGI.");

        p.EmecefActif = r.Actif;
        p.EmecefIfu = ifu.Length == 0 ? null : ifu;
        p.EmecefModeTest = r.ModeTest;
        p.EmecefRegimeTps = r.RegimeTps;
        await _commerce.SaveChangesAsync(ct);
        return await ParametresAsync(ct);
    }

    /// <summary>e-MECeF est le système de la DGI du Bénin : réservé aux structures dont le pays est le Bénin.</summary>
    private async Task<bool> EstAuBeninAsync(CancellationToken ct)
        => await _db.Tenants.IgnoreQueryFilters().Where(t => t.Id == _currentUser.TenantId)
               .Select(t => t.Pays.CodeISO).FirstOrDefaultAsync(ct) == "BJ";

    /// <summary>Vérifie le jeton auprès de la DGI (IFU, NIM, date d'expiration).</summary>
    public async Task<TestEmecefDto> TesterAsync(CancellationToken ct)
    {
        var p = await _commerce.ParametresOuDefautAsync(ct);
        if (Dechiffrer(p.EmecefJetonChiffre) is not { } jeton)
            return new(false, "Aucun jeton enregistré.", null, null, null);
        try
        {
            var s = await _client.StatutAsync(p.EmecefModeTest, jeton, ct);
            if (!s.Statut) return new(false, "La DGI indique que le service n'est pas actif pour ce jeton.", s.Ifu, s.Nim, s.JetonValideJusquau);
            if (!string.IsNullOrEmpty(p.EmecefIfu) && s.Ifu is { Length: > 0 } && s.Ifu != p.EmecefIfu)
                return new(false, $"Ce jeton appartient à l'IFU {s.Ifu}, pas à {p.EmecefIfu}.", s.Ifu, s.Nim, s.JetonValideJusquau);
            return new(true, "Connexion à la DGI réussie.", s.Ifu, s.Nim, s.JetonValideJusquau);
        }
        catch (EmecefException e)
        {
            return new(false, e.Message, null, null, null);
        }
    }

    // ─── Normalisation des tickets ────────────────────────────────────────────

    /// <summary>Facture de vente (FV) du ticket. Ne lève jamais : en cas d'échec, le ticket est marqué « à renvoyer ».</summary>
    public Task<EmecefTicketDto?> NormaliserVenteAsync(Guid venteId, CancellationToken ct)
        => NormaliserAsync(venteId, "FV", ct);

    /// <summary>Facture d'avoir (FA) après annulation d'un ticket déjà normalisé.</summary>
    public Task<EmecefTicketDto?> AvoirVenteAsync(Guid venteId, CancellationToken ct)
        => NormaliserAsync(venteId, "FA", ct);

    /// <summary>Renvoie un ticket resté en erreur (FA si le ticket est annulé et que son FV est normalisé).</summary>
    public async Task<EmecefTicketDto?> RenvoyerAsync(Guid venteId, CancellationToken ct)
    {
        var fv = await _commerce.NormalisationsEmecef.AsNoTracking().FirstOrDefaultAsync(n => n.VenteId == venteId && n.TypeFacture == "FV", ct);
        if (fv is { Statut: StatutEmecef.Normalisee })
        {
            var annulee = await _commerce.Ventes.AnyAsync(v => v.Id == venteId && v.Statut == StatutVente.Annulee, ct);
            return annulee ? await AvoirVenteAsync(venteId, ct) : VersDto(fv, null);
        }
        return await NormaliserVenteAsync(venteId, ct);
    }

    public async Task<List<TicketEmecefEnErreurDto>> EnErreurAsync(CancellationToken ct)
        => await (from n in _commerce.NormalisationsEmecef.AsNoTracking()
                  join v in _commerce.Ventes.AsNoTracking() on n.VenteId equals v.Id
                  where n.Statut != StatutEmecef.Normalisee
                  orderby v.DateVente descending
                  select new TicketEmecefEnErreurDto(v.Id, v.NumeroTicket, v.DateVente, v.TotalTTC, n.TypeFacture, n.MessageErreur, n.Tentatives))
                 .Take(200).ToListAsync(ct);

    /// <summary>Informations e-MECeF à imprimer sur le reçu (facture de vente), ou null si le ticket n'est pas concerné.</summary>
    public async Task<EmecefTicketDto?> InfosAsync(Guid venteId, CancellationToken ct, bool horsFiltre = false)
    {
        var normalisations = horsFiltre ? _commerce.NormalisationsEmecef.IgnoreQueryFilters() : _commerce.NormalisationsEmecef;
        var n = await normalisations.AsNoTracking().FirstOrDefaultAsync(x => x.VenteId == venteId && x.TypeFacture == "FV", ct);
        if (n is null) return null;
        var parametres = horsFiltre ? _commerce.Parametres.IgnoreQueryFilters() : _commerce.Parametres;
        var ifu = await parametres.AsNoTracking().Where(p => p.TenantId == n.TenantId).Select(p => p.EmecefIfu).FirstOrDefaultAsync(ct);
        return VersDto(n, ifu);
    }

    private async Task<EmecefTicketDto?> NormaliserAsync(Guid venteId, string type, CancellationToken ct)
    {
        var p = await _commerce.ParametresOuDefautAsync(ct);
        if (!p.EmecefActif || !await EstAuBeninAsync(ct)) return null;

        var vente = await _commerce.Ventes.Include(v => v.Lignes).Include(v => v.Paiements).AsSplitQuery()
            .FirstOrDefaultAsync(v => v.Id == venteId, ct);
        if (vente is null) return null;
        if (type == "FV" && vente.Statut == StatutVente.Annulee)
        {
            // Ticket annulé avant d'avoir été normalisé : plus rien à envoyer à la DGI
            var enAttente = await _commerce.NormalisationsEmecef.AsNoTracking()
                .FirstOrDefaultAsync(x => x.VenteId == venteId && x.TypeFacture == "FV" && x.Statut != StatutEmecef.Normalisee, ct);
            if (enAttente is not null) await AbandonnerFvAsync(enAttente.Id, p, ct);
            return null;
        }

        string? reference = null;
        if (type == "FA")
        {
            var fv = await _commerce.NormalisationsEmecef.AsNoTracking()
                .FirstOrDefaultAsync(n => n.VenteId == venteId && n.TypeFacture == "FV", ct);
            if (fv is not { Statut: StatutEmecef.Normalisee, CodeMecef: { } code })
            {
                // Ticket jamais normalisé : rien à annuler chez la DGI ; on abandonne la demande en attente éventuelle
                if (fv is { Statut: not StatutEmecef.Normalisee }) await AbandonnerFvAsync(fv.Id, p, ct);
                return null;
            }
            reference = code.Replace("-", "");
        }

        var n = await _commerce.NormalisationsEmecef.FirstOrDefaultAsync(x => x.VenteId == venteId && x.TypeFacture == type, ct);
        if (n is { Statut: StatutEmecef.Normalisee }) return VersDto(n, p.EmecefIfu);
        if (n is null)
        {
            n = new NormalisationEmecef { VenteId = venteId, TypeFacture = type, ModeTest = p.EmecefModeTest };
            _commerce.NormalisationsEmecef.Add(n);
        }
        n.Tentatives++;
        n.DateDerniereTentative = DateTime.UtcNow;
        n.ModeTest = p.EmecefModeTest;

        try
        {
            var jeton = Dechiffrer(p.EmecefJetonChiffre) ?? throw new EmecefException("Aucun jeton e-MECeF enregistré.");
            if (string.IsNullOrEmpty(p.EmecefIfu)) throw new EmecefException("IFU de l'entreprise non renseigné.");

            ElementsSecuriteDgi? securite = null;

            // Demande déjà envoyée mais pas confirmée (coupure réseau) : on tente d'abord de la confirmer
            if (!string.IsNullOrEmpty(n.Uid))
            {
                try { securite = await _client.ConfirmerAsync(n.ModeTest, jeton, n.Uid, ct); }
                catch (EmecefException) { n.Uid = null; /* expirée chez la DGI : on renvoie */ }
            }

            if (securite is null)
            {
                var demande = await ConstruireDemandeAsync(vente, p, type, reference, ct);
                var attendu = demande.Items.Sum(i => i.Prix * (decimal)i.Quantite);

                var reponse = await _client.CreerFactureAsync(n.ModeTest, jeton, demande, ct);
                n.Uid = reponse.Uid;
                n.TotalDgi = reponse.Total;
                await _commerce.SaveChangesAsync(ct);   // uid gardé : permet de confirmer plus tard si la suite échoue

                if (Math.Abs(reponse.Total - attendu) > 1)
                {
                    try { await _client.AbandonnerAsync(n.ModeTest, jeton, reponse.Uid!, ct); } catch (EmecefException) { }
                    n.Uid = null;
                    throw new EmecefException($"Total calculé par la DGI ({reponse.Total:N0}) différent du ticket ({attendu:N0}).");
                }
                securite = await _client.ConfirmerAsync(n.ModeTest, jeton, reponse.Uid!, ct);
            }

            n.Statut = StatutEmecef.Normalisee;
            n.CodeMecef = securite.CodeMecef;
            n.QrCode = securite.QrCode;
            n.Compteurs = securite.Compteurs;
            n.Nim = securite.Nim;
            n.DateMecef = securite.DateHeure;
            n.MessageErreur = null;
        }
        catch (EmecefException e)
        {
            n.Statut = StatutEmecef.Erreur;
            n.MessageErreur = e.Message.Length > 500 ? e.Message[..500] : e.Message;
            _log.LogWarning("e-MECeF {Type} du ticket {Ticket} non normalisé : {Erreur}", type, vente.NumeroTicket, e.Message);
        }

        try { await _commerce.SaveChangesAsync(ct); }
        catch (DbUpdateException e)
        {
            // Deux envois simultanés du même ticket : l'autre a gagné, on relit son résultat
            _log.LogWarning(e, "e-MECeF : enregistrement concurrent du ticket {Ticket}", vente.NumeroTicket);
            return type == "FV" ? await InfosAsync(venteId, ct) : null;
        }
        return VersDto(n, p.EmecefIfu);
    }

    private async Task AbandonnerFvAsync(Guid normalisationId, ParametresCommerce p, CancellationToken ct)
    {
        var fv = await _commerce.NormalisationsEmecef.FirstAsync(x => x.Id == normalisationId, ct);
        if (!string.IsNullOrEmpty(fv.Uid) && Dechiffrer(p.EmecefJetonChiffre) is { } jeton)
        {
            try { await _client.AbandonnerAsync(fv.ModeTest, jeton, fv.Uid, ct); } catch (EmecefException) { }
        }
        _commerce.NormalisationsEmecef.Remove(fv);   // ticket annulé avant normalisation : plus rien à envoyer
        await _commerce.SaveChangesAsync(ct);
    }

    private async Task<DemandeFactureDgi> ConstruireDemandeAsync(Vente v, ParametresCommerce p, string type, string? reference, CancellationToken ct)
    {
        var demande = new DemandeFactureDgi { Ifu = p.EmecefIfu!, Type = type, Reference = reference };

        foreach (var l in v.Lignes)
        {
            var groupe = p.EmecefRegimeTps ? "E" : l.TauxTva == 0 ? "A" : "B";
            var montant = Math.Round(l.MontantTTC, 0, MidpointRounding.AwayFromZero);
            var qteEntiere = l.Quantite > 0 && l.Quantite == Math.Floor(l.Quantite);

            if (qteEntiere && montant % l.Quantite == 0)
            {
                var prix = (long)(montant / l.Quantite);
                var prixOrigine = (long)Math.Round(l.PrixUnitaireTTC, 0, MidpointRounding.AwayFromZero);
                demande.Items.Add(new ArticleDgi
                {
                    Code = l.CodeBarres,
                    Nom = Couper(l.Libelle, 100),
                    Prix = prix,
                    Quantite = (double)l.Quantite,
                    GroupeTaxe = groupe,
                    PrixOrigine = prixOrigine != prix ? prixOrigine : null,
                    Modification = prixOrigine != prix ? (l.RemisePourcent > 0 ? $"Remise {l.RemisePourcent:0.##} %" : "Remise") : null
                });
            }
            else
            {
                // Vente au poids ou remise qui ne tombe pas juste : une ligne au montant exact
                demande.Items.Add(new ArticleDgi
                {
                    Code = l.CodeBarres,
                    Nom = Couper($"{l.Libelle} ({l.Quantite:0.###} x {l.PrixUnitaireTTC:0.##})", 100),
                    Prix = (long)montant,
                    Quantite = 1,
                    GroupeTaxe = groupe
                });
            }
        }

        var total = demande.Items.Sum(i => (long)Math.Round(i.Prix * i.Quantite));
        demande.Paiements = v.Paiements
            .GroupBy(x => ModeDgi(x.Mode))
            .Select(g => new PaiementDgi { Nom = g.Key, Montant = (long)Math.Round(g.Sum(x => x.Montant), 0, MidpointRounding.AwayFromZero) })
            .Where(x => x.Montant > 0)
            .ToList();
        if (demande.Paiements.Count == 0)
            demande.Paiements.Add(new PaiementDgi { Nom = "ESPECES", Montant = total });
        var ecart = total - demande.Paiements.Sum(x => x.Montant);   // arrondis : la somme doit égaler le total
        if (ecart != 0) demande.Paiements.OrderByDescending(x => x.Montant).First().Montant += ecart;

        if (v.ClientId is { } clientId)
        {
            var c = await _commerce.Clients.AsNoTracking().FirstOrDefaultAsync(x => x.Id == clientId, ct);
            if (c is not null)
            {
                var nif = new string((c.Nif ?? "").Where(char.IsDigit).ToArray());
                demande.Client = new ClientDgi
                {
                    Ifu = nif.Length == 13 ? nif : null,
                    Nom = Couper(c.Nom, 100),
                    Contact = string.IsNullOrWhiteSpace(c.Telephone) ? null : c.Telephone,
                    Adresse = string.IsNullOrWhiteSpace(c.Adresse) ? null : Couper(c.Adresse, 100)
                };
            }
        }

        var caissier = await _db.Utilisateurs.AsNoTracking().IgnoreQueryFilters()
            .Where(u => u.Id == v.CaissierId).Select(u => new { u.Prenom, u.Nom }).FirstOrDefaultAsync(ct);
        demande.Operateur = new OperateurDgi
        {
            Id = v.CaissierId.ToString("N")[..8],
            Nom = caissier is null ? "Caisse" : $"{caissier.Prenom} {caissier.Nom}".Trim()
        };
        return demande;
    }

    private static string ModeDgi(ModePaiement m) => m switch
    {
        ModePaiement.Especes => "ESPECES",
        ModePaiement.Carte => "CARTEBANCAIRE",
        ModePaiement.MobileMoney => "MOBILEMONEY",
        ModePaiement.Credit => "CREDIT",
        _ => "AUTRE"
    };

    private static EmecefTicketDto VersDto(NormalisationEmecef n, string? ifu)
        => new(n.Statut.ToString(), ifu, n.CodeMecef, n.QrCode, n.Compteurs, n.Nim, n.DateMecef, n.ModeTest, n.MessageErreur);

    private static string Couper(string s, int max) => s.Length <= max ? s : s[..max];

    // ─── Chiffrement du jeton (AES-GCM) ───────────────────────────────────────

    private string Chiffrer(string texte)
    {
        var clair = Encoding.UTF8.GetBytes(texte);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var chiffre = new byte[clair.Length];
        using var aes = new AesGcm(_cle, 16);
        aes.Encrypt(nonce, clair, chiffre, tag);
        return Convert.ToBase64String([.. nonce, .. tag, .. chiffre]);
    }

    private string? Dechiffrer(string? valeur)
    {
        if (string.IsNullOrEmpty(valeur)) return null;
        try
        {
            var octets = Convert.FromBase64String(valeur);
            var clair = new byte[octets.Length - 28];
            using var aes = new AesGcm(_cle, 16);
            aes.Decrypt(octets[..12], octets[28..], octets[12..28], clair);
            return Encoding.UTF8.GetString(clair);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException)
        {
            _log.LogWarning("Jeton e-MECeF illisible (clé de chiffrement changée ?) : à ressaisir.");
            return null;
        }
    }
}
