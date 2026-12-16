using Finama.API.Services;
using Finama.Commerce.Core.DTOs;
using Finama.Commerce.Infrastructure.Services;
using Finama.Core.Entities;
using Finama.Core.Securite;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace Finama.API.Controllers;

/// <summary>
/// Retour d'articles sur un ticket (une partie ou tout), même caisse clôturée.
/// Même règle que l'annulation : sans la permission « Annuler un ticket », un responsable valide avec son e-mail et son mot de passe.
/// </summary>
[ApiController]
[Route("api/commerce/pos")]
[Authorize(Policy = Policies.Commercial)]
public class RetoursVenteController : ControllerBase
{
    private readonly IRetoursVenteService _retours;
    private readonly AppDbContext _db;
    private readonly IPermissionsService _permissions;
    private readonly ILiaisonComptableService _liaison;
    private readonly ILogger<RetoursVenteController> _log;

    public RetoursVenteController(IRetoursVenteService retours, AppDbContext db, IPermissionsService permissions,
        ILiaisonComptableService liaison, ILogger<RetoursVenteController> log)
    {
        _retours = retours;
        _db = db;
        _permissions = permissions;
        _liaison = liaison;
        _log = log;
    }

    /// <summary>Articles du ticket avec ce qui peut encore être rendu, et les retours déjà faits.</summary>
    [HttpGet("ventes/{venteId:guid}/retour")]
    public async Task<IActionResult> RetourPossible(Guid venteId, CancellationToken ct)
        => Ok(await _retours.RetourPossibleAsync(venteId, ct));

    [HttpPost("ventes/{venteId:guid}/retours")]
    [EnableRateLimiting("auth")]   // limite les essais de mot de passe du gérant
    public async Task<IActionResult> Creer(Guid venteId, [FromBody] CreerRetourRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var utilisateurId))
            return Unauthorized();

        Guid autoriseParId;
        if ((await _permissions.DeAsync(User)).Contains(Perm.CaisseAnnuler))
        {
            autoriseParId = utilisateurId;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.GerantEmail) || string.IsNullOrWhiteSpace(request.GerantMotDePasse))
                return BadRequest(new { message = "Le retour doit être validé par le gérant : e-mail et mot de passe du gérant." });

            var email = request.GerantEmail.Trim().ToLowerInvariant();
            var gerant = await _db.Utilisateurs.AsNoTracking().FirstOrDefaultAsync(u => u.Email.ToLower() == email && u.EstActif, ct);
            if (gerant is null || !BCrypt.Net.BCrypt.Verify(request.GerantMotDePasse, gerant.MotDePasseHash.Trim()))
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Identifiants incorrects : retour refusé." });
            if (!(await _permissions.DeUtilisateurAsync(gerant.Id)).Contains(Perm.CaisseAnnuler))
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Cette personne n'a pas le droit de valider un retour." });

            autoriseParId = gerant.Id;
        }

        var nom = await _db.Utilisateurs.AsNoTracking().Where(u => u.Id == utilisateurId)
            .Select(u => (u.Prenom + " " + u.Nom).Trim()).FirstOrDefaultAsync(ct) ?? "";
        var resultat = await _retours.CreerAsync(venteId, request, autoriseParId, nom, ct);

        try { await _liaison.ComptabiliserRetourAsync(resultat.Retour.Id, utilisateurId, CancellationToken.None); }
        catch (Exception ex) { _log.LogWarning(ex, "Liaison comptable : retour {Id}", resultat.Retour.Id); }

        return Ok(resultat);
    }
}
