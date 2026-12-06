using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Finama.Commerce.Core.DTOs;
using Finama.Core.Securite;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>
/// Remises de caisse au-delà du seuil « sans validation » : même règle que l'annulation d'un ticket.
///  • l'utilisateur a la permission « Annuler un ticket » (gérant…) : il accorde la remise lui-même ;
///  • sinon le gérant saisit son e-mail et son mot de passe sur la caisse. Finama lui remet un jeton
///    valable quelques minutes pour CE ticket seulement (lié au caissier et à l'identifiant du ticket).
/// Le contrôle du seuil et du maximum reste fait par le service de vente.
/// </summary>
public interface IAutorisationRemiseService
{
    /// <summary>Vérifie les identifiants du gérant et renvoie un jeton pour le ticket, ou un message d'erreur.</summary>
    Task<(string? Jeton, string? Gerant, string? Erreur)> AutoriserAsync(ClaimsPrincipal caissier, string email, string motDePasse, Guid clientRequestId, CancellationToken ct);

    /// <summary>Qui a autorisé les remises de cette vente (null si personne).</summary>
    Task<Guid?> AutoriseParAsync(ClaimsPrincipal caissier, CreerVenteRequest vente, CancellationToken ct);
}

public class AutorisationRemiseService : IAutorisationRemiseService
{
    private static readonly TimeSpan DureeJeton = TimeSpan.FromMinutes(15);

    private readonly AppDbContext _db;
    private readonly IPermissionsService _permissions;
    private readonly ITimeLimitedDataProtector _protecteur;

    public AutorisationRemiseService(AppDbContext db, IPermissionsService permissions, IDataProtectionProvider dp)
    {
        _db = db;
        _permissions = permissions;
        _protecteur = dp.CreateProtector("Finama.Caisse.Remise").ToTimeLimitedDataProtector();
    }

    public async Task<(string? Jeton, string? Gerant, string? Erreur)> AutoriserAsync(
        ClaimsPrincipal caissier, string email, string motDePasse, Guid clientRequestId, CancellationToken ct)
    {
        if (UtilisateurId(caissier) is not { } caissierId) return (null, null, "Session invalide.");
        if (clientRequestId == Guid.Empty) return (null, null, "Ticket non identifié.");
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(motDePasse))
            return (null, null, "Saisissez l'e-mail et le mot de passe du gérant.");

        var mail = email.Trim().ToLowerInvariant();
        // Filtre multi-entreprise automatique : seul un utilisateur de CETTE entreprise est accepté
        var gerant = await _db.Utilisateurs.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email.ToLower() == mail && u.EstActif, ct);

        if (gerant is null || !BCrypt.Net.BCrypt.Verify(motDePasse, gerant.MotDePasseHash.Trim()))
            return (null, null, "Identifiants incorrects : remise refusée.");

        if (!(await _permissions.DeUtilisateurAsync(gerant.Id)).Contains(Perm.CaisseAnnuler))
            return (null, null, "Cette personne n'a pas le droit de valider une remise.");

        var jeton = _protecteur.Protect($"{Tenant(caissier)}|{caissierId}|{clientRequestId}|{gerant.Id}", DureeJeton);
        return (jeton, $"{gerant.Prenom} {gerant.Nom}".Trim(), null);
    }

    public async Task<Guid?> AutoriseParAsync(ClaimsPrincipal caissier, CreerVenteRequest vente, CancellationToken ct)
    {
        if (vente.Lignes is null || !vente.Lignes.Any(l => (l.RemisePourcent ?? 0) > 0 || (l.RemiseMontant ?? 0) > 0)) return null;
        if (UtilisateurId(caissier) is not { } caissierId) return null;

        if ((await _permissions.DeAsync(caissier)).Contains(Perm.CaisseAnnuler))
            return caissierId;

        if (string.IsNullOrWhiteSpace(vente.JetonRemise)) return null;
        try
        {
            var morceaux = _protecteur.Unprotect(vente.JetonRemise).Split('|');
            if (morceaux.Length == 4
                && morceaux[0] == Tenant(caissier)
                && morceaux[1] == caissierId.ToString()
                && morceaux[2] == vente.ClientRequestId.ToString()
                && Guid.TryParse(morceaux[3], out var gerantId))
                return gerantId;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // Jeton expiré ou falsifié : la vente sera refusée si la remise dépasse le seuil.
        }
        return null;
    }

    private static Guid? UtilisateurId(ClaimsPrincipal u)
        => Guid.TryParse(u.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? u.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var id) ? id : null;

    private static string Tenant(ClaimsPrincipal u) => u.FindFirst("tenant_id")?.Value ?? "";
}
