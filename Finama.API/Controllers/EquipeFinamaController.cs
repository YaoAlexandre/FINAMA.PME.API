using System.Security.Claims;
using System.Security.Cryptography;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Controllers;

/// <summary>
/// Comptes de l'équipe Finama (sans entreprise) : super-administrateurs et support.
/// Le support aide les clients (mode support, essais, demandes d'accès) sans toucher aux paiements ni supprimer.
/// Réservé aux super-administrateurs.
/// </summary>
[ApiController]
[Route("api/superadmin/equipe")]
[Authorize(Roles = "SuperAdmin")]
public class EquipeFinamaController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IEmailService _email;
    private readonly IJournalAdminService _journal;

    public EquipeFinamaController(AppDbContext db, IEmailService email, IJournalAdminService journal)
    {
        _db = db;
        _email = email;
        _journal = journal;
    }

    public record MembreEquipeDto(Guid Id, string Prenom, string Nom, string Email, string Role, bool EstActif, DateTime? DerniereConnexion, bool EstMoi);
    public record CreerMembreRequest(string Prenom, string Nom, string Email, RoleUtilisateur Role);
    public record ChangerRoleRequest(RoleUtilisateur Role);

    private IQueryable<Utilisateur> Equipe() => _db.Utilisateurs.IgnoreQueryFilters()
        .Where(u => (u.Role == RoleUtilisateur.SuperAdmin || u.Role == RoleUtilisateur.Support) && !u.IsDeleted);

    private Guid? MoiId() => Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value, out var id) ? id : null;

    [HttpGet]
    public async Task<IActionResult> Lister(CancellationToken ct)
    {
        var moi = MoiId();
        var membres = await Equipe().AsNoTracking()
            .OrderByDescending(u => u.Role).ThenBy(u => u.Prenom)
            .Select(u => new MembreEquipeDto(u.Id, u.Prenom, u.Nom, u.Email, u.Role.ToString(), u.EstActif, u.DerniereConnexionAt, u.Id == moi))
            .ToListAsync(ct);
        return Ok(membres);
    }

    [HttpPost]
    public async Task<IActionResult> Creer([FromBody] CreerMembreRequest r, CancellationToken ct)
    {
        if (!RolesPlateforme.Est(r.Role)) return BadRequest(new { message = "Rôle invalide : Support ou SuperAdmin." });
        var email = (r.Email ?? "").Trim().ToLowerInvariant();
        if (email.Length < 5 || !email.Contains('@') || email.Length > 200) return BadRequest(new { message = "Adresse e-mail invalide." });
        if (string.IsNullOrWhiteSpace(r.Prenom) || r.Prenom.Trim().Length > 100 || (r.Nom ?? "").Trim().Length > 100)
            return BadRequest(new { message = "Indiquez le prénom (100 caractères au plus)." });
        if (await _db.Utilisateurs.IgnoreQueryFilters().AnyAsync(u => u.Email == email && !u.IsDeleted, ct))
            return BadRequest(new { message = "Cette adresse e-mail est déjà utilisée par un compte Finama." });

        var motDePasseTemp = "Finama@" + RandomNumberGenerator.GetInt32(100000, 999999);
        var membre = new Utilisateur
        {
            TenantId = null,
            Prenom = r.Prenom.Trim(),
            Nom = (r.Nom ?? "").Trim(),
            Email = email,
            Role = r.Role,
            MotDePasseHash = BCrypt.Net.BCrypt.HashPassword(motDePasseTemp),
            DoitChangerMotDePasse = true,
            EstActif = true
        };
        _db.Utilisateurs.Add(membre);
        await _db.SaveChangesAsync(ct);
        await _journal.NoterAsync("Membre de l'équipe ajouté", email, null, Libelle(r.Role));

        var envoye = await EnvoyerIdentifiantsAsync(membre, motDePasseTemp, nouveau: true);
        return Ok(new
        {
            message = envoye
                ? $"Compte {Libelle(r.Role)} créé : les identifiants ont été envoyés à {email}."
                : $"Compte créé, mais l'e-mail n'a pas pu partir. Réinitialisez le mot de passe pour renvoyer les identifiants."
        });
    }

    [HttpPut("{id:guid}/role")]
    public async Task<IActionResult> ChangerRole(Guid id, [FromBody] ChangerRoleRequest r, CancellationToken ct)
    {
        if (!RolesPlateforme.Est(r.Role)) return BadRequest(new { message = "Rôle invalide : Support ou SuperAdmin." });
        if (id == MoiId()) return BadRequest(new { message = "Vous ne pouvez pas changer votre propre rôle." });
        var membre = await Equipe().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (membre is null) return NotFound(new { message = "Membre introuvable." });
        if (membre.Role == RoleUtilisateur.SuperAdmin && r.Role != RoleUtilisateur.SuperAdmin && !await AutreSuperAdminActifAsync(id, ct))
            return BadRequest(new { message = "Il doit rester au moins un super-administrateur actif." });

        membre.Role = r.Role;
        membre.RefreshToken = null;          // les nouveaux droits s'appliquent à la prochaine connexion
        membre.RefreshTokenExpireAt = null;
        membre.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await _journal.NoterAsync("Rôle de l'équipe modifié", membre.Email, null, Libelle(r.Role));
        return Ok(new { message = $"{membre.Prenom} est maintenant {Libelle(r.Role)}. Le changement s'applique à sa prochaine connexion." });
    }

    [HttpPut("{id:guid}/statut")]
    public async Task<IActionResult> ChangerStatut(Guid id, [FromQuery] bool actif, CancellationToken ct)
    {
        if (id == MoiId()) return BadRequest(new { message = "Vous ne pouvez pas désactiver votre propre compte." });
        var membre = await Equipe().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (membre is null) return NotFound(new { message = "Membre introuvable." });
        if (!actif && membre.Role == RoleUtilisateur.SuperAdmin && !await AutreSuperAdminActifAsync(id, ct))
            return BadRequest(new { message = "Il doit rester au moins un super-administrateur actif." });

        membre.EstActif = actif;
        if (!actif) { membre.RefreshToken = null; membre.RefreshTokenExpireAt = null; }   // déconnecté au prochain renouvellement
        membre.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await _journal.NoterAsync(actif ? "Membre de l'équipe réactivé" : "Membre de l'équipe désactivé", membre.Email);
        return Ok(new { message = actif ? "Compte réactivé." : "Compte désactivé : il ne peut plus se connecter." });
    }

    [HttpPost("{id:guid}/reinitialiser-mot-de-passe")]
    public async Task<IActionResult> Reinitialiser(Guid id, CancellationToken ct)
    {
        var membre = await Equipe().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (membre is null) return NotFound(new { message = "Membre introuvable." });

        var motDePasseTemp = "Finama@" + RandomNumberGenerator.GetInt32(100000, 999999);
        membre.MotDePasseHash = BCrypt.Net.BCrypt.HashPassword(motDePasseTemp);
        membre.DoitChangerMotDePasse = true;
        membre.RefreshToken = null;
        membre.RefreshTokenExpireAt = null;
        membre.OtpCode = null;
        membre.OtpExpireAt = null;
        await _db.SaveChangesAsync(ct);
        await _journal.NoterAsync("Mot de passe réinitialisé (équipe)", membre.Email);

        var envoye = await EnvoyerIdentifiantsAsync(membre, motDePasseTemp, nouveau: false);
        return Ok(new { message = envoye ? $"Nouveau mot de passe temporaire envoyé à {membre.Email}." : "Mot de passe réinitialisé, mais l'e-mail n'a pas pu partir." });
    }

    private Task<bool> AutreSuperAdminActifAsync(Guid saufId, CancellationToken ct)
        => Equipe().AnyAsync(u => u.Id != saufId && u.Role == RoleUtilisateur.SuperAdmin && u.EstActif, ct);

    private static string Libelle(RoleUtilisateur r) => r == RoleUtilisateur.SuperAdmin ? "super-administrateur" : "support";

    private async Task<bool> EnvoyerIdentifiantsAsync(Utilisateur u, string motDePasseTemp, bool nouveau)
    {
        try
        {
            var prenom = System.Net.WebUtility.HtmlEncode(u.Prenom);
            var intro = nouveau
                ? $"Un compte <b>{Libelle(u.Role)}</b> de l'équipe Finama vient d'être créé pour vous."
                : "Votre mot de passe Finama a été réinitialisé.";
            await _email.SendEmailAsync(u.Email, nouveau ? "Votre accès à l'équipe Finama" : "Réinitialisation de votre mot de passe Finama",
                $"<p>Bonjour {prenom},</p><p>{intro}</p><p>Identifiant : <b>{System.Net.WebUtility.HtmlEncode(u.Email)}</b><br/>Mot de passe temporaire : <b>{motDePasseTemp}</b></p><p>Vous devrez le changer à votre première connexion sur https://app.finamaweb.com.</p>");
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EMAIL WARNING] Équipe Finama : {ex.Message}");
            return false;
        }
    }
}
