using Finama.Core.DTOs;
using Finama.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;

namespace Finama.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[EnableRateLimiting(RateLimits.Auth)]
public class AuthController : ControllerBase
{
    private readonly IAuthService _authService;

    public AuthController(IAuthService authService)
    {
        _authService = authService;
    }

    /// <summary>Étape 1 : email + mot de passe. Renvoie RequiresOtp=true ou directement les jetons (appareil de confiance).</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
        => Ok(await _authService.LoginAsync(request));

    /// <summary>Étape 2 : validation du code OTP reçu par email (5 tentatives max par code).</summary>
    [HttpPost("verify-otp")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> VerifyOtp([FromBody] VerifyOtpRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.CodeOtp))
            return BadRequest(new { message = "L'email et le code OTP sont obligatoires." });

        return Ok(await _authService.VerifierOtpAsync(request));
    }

    /// <summary>
    /// Mot de passe oublié, étape 1 : envoie un code par e-mail si le compte existe.
    /// Réponse identique dans tous les cas (pas d'énumération des comptes).
    /// </summary>
    [HttpPost("mot-de-passe-oublie")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimits.Public)]
    public async Task<IActionResult> MotDePasseOublie([FromBody] MotDePasseOublieRequest request)
    {
        await _authService.DemanderReinitialisationAsync(request);
        return Ok(new { message = "Si un compte existe avec cette adresse, un code de réinitialisation vient d'y être envoyé." });
    }

    /// <summary>Mot de passe oublié, étape 2 : code reçu par e-mail + nouveau mot de passe.</summary>
    [HttpPost("reinitialiser-mot-de-passe")]
    [AllowAnonymous]
    public async Task<IActionResult> ReinitialiserMotDePasse([FromBody] ReinitialiserMotDePasseRequest request)
    {
        await _authService.ReinitialiserMotDePasseAsync(request);
        return Ok(new { message = "Mot de passe modifié. Vous pouvez vous connecter avec votre nouveau mot de passe." });
    }

    /// <summary>
    /// Création directe d'un tenant : réservée au SuperAdmin.
    /// Le parcours public passe par POST /api/demandesacces/soumettre puis approbation.
    /// </summary>
    [HttpPost("register")]
    [Authorize(Policy = Policies.SuperAdmin)]
    public async Task<IActionResult> Register([FromBody] RegisterTenantRequest request)
    {
        var result = await _authService.RegisterTenantAsync(request);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    /// <summary>
    /// Renouvelle la session. Un refus est un cas normal (session expirée, autre appareil, autre base) :
    /// il est géré ici en 401 simple, sans remonter comme une erreur (pas d'arrêt du débogueur).
    /// </summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<IActionResult> Refresh([FromBody] RefreshTokenRequest request)
    {
        try
        {
            return Ok(await _authService.RefreshTokenAsync(request));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { statut = 401, code = "SESSION_EXPIREE", message = ex.Message });
        }
    }

    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout()
    {
        if (Guid.TryParse(ObtenirUtilisateurId(), out var utilisateurId))
            await _authService.LogoutAsync(utilisateurId);

        return NoContent();
    }

    [HttpGet("me")]
    [Authorize]
    public IActionResult Me() => Ok(new
    {
        Id = ObtenirUtilisateurId(),
        Email = User.FindFirst("email")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value,
        Nom = User.FindFirst("nom")?.Value,
        Role = User.FindFirst(ClaimTypes.Role)?.Value ?? User.FindFirst("role")?.Value,
        TenantId = User.FindFirst("tenant_id")?.Value,
        TenantNom = User.FindFirst("tenant_nom")?.Value,
        DoitChangerMotDePasse = User.HasClaim("pwd_change", "1"),
    });

    /// <summary>Change le mot de passe et renvoie une nouvelle session (Session) sans le claim pwd_change.</summary>
    [HttpPost("changer-mot-de-passe")]
    [Authorize]
    public async Task<IActionResult> ChangerMotDePasse([FromBody] ChangerMotDePasseRequest request)
    {
        if (!Guid.TryParse(ObtenirUtilisateurId(), out var userId))
            return Unauthorized();

        var result = await _authService.DefinirNouveauMotDePasseAsync(userId, request);
        return result.IsSuccess ? Ok(result) : BadRequest(result);
    }

    // ─── Plusieurs structures (entreprises) avec le même compte ───

    /// <summary>Structures accessibles avec ce compte (menu « Changer de structure »).</summary>
    [HttpGet("structures")]
    [Authorize]
    [DisableRateLimiting]   // simple lecture : ouvrir le menu ne consomme pas le quota des connexions
    public async Task<IActionResult> Structures()
    {
        if (!Guid.TryParse(ObtenirUtilisateurId(), out var userId)) return Unauthorized();
        return Ok(await _authService.StructuresAsync(userId));
    }

    /// <summary>Passe dans une autre structure : nouvelle session (jetons) pour cette entreprise.</summary>
    [HttpPost("changer-structure")]
    [Authorize]
    public async Task<IActionResult> ChangerStructure([FromBody] ChangerStructureRequest request)
    {
        if (!Guid.TryParse(ObtenirUtilisateurId(), out var userId)) return Unauthorized();
        return Ok(await _authService.ChangerStructureAsync(userId, request.TenantId));
    }

    /// <summary>Le gérant crée une nouvelle structure ; la session bascule dessus.</summary>
    [HttpPost("structures")]
    [Authorize(Policy = Policies.AdminTenant)]
    public async Task<IActionResult> CreerStructure([FromBody] CreerStructureRequest request)
    {
        if (!Guid.TryParse(ObtenirUtilisateurId(), out var userId)) return Unauthorized();
        return Ok(await _authService.CreerStructureAsync(userId, request));
    }

    /// <summary>Personnes de mes autres structures, à qui je peux donner accès à la structure actuelle.</summary>
    [HttpGet("structures/personnes")]
    [Authorize(Policy = Policies.AdminTenant)]
    [DisableRateLimiting]
    public async Task<IActionResult> PersonnesAutresStructures()
    {
        if (!Guid.TryParse(ObtenirUtilisateurId(), out var userId)) return Unauthorized();
        return Ok(await _authService.PersonnesAutresStructuresAsync(userId));
    }

    /// <summary>Donne à une personne d'une autre de mes structures l'accès à la structure actuelle.</summary>
    [HttpPost("structures/acces")]
    [Authorize(Policy = Policies.AdminTenant)]
    public async Task<IActionResult> DonnerAccesStructure([FromBody] DonnerAccesStructureRequest request)
    {
        if (!Guid.TryParse(ObtenirUtilisateurId(), out var userId)) return Unauthorized();
        await _authService.DonnerAccesStructureAsync(userId, request);
        return Ok(new { message = "Accès donné : la personne voit maintenant cette structure dans « Mes structures »." });
    }

    private string? ObtenirUtilisateurId()
        => User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
}