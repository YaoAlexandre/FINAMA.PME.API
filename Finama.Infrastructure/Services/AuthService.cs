using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Seeds;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Finama.Infrastructure.Services;

public interface IAuthService
{
    Task<AuthResponse> LoginAsync(LoginRequest request);
    Task<AuthResponse> RegisterTenantAsync(RegisterTenantRequest request);
    Task<AuthResponse> VerifierOtpAsync(VerifyOtpRequest request);
    Task<AuthResponse> RefreshTokenAsync(RefreshTokenRequest request);
    Task LogoutAsync(Guid utilisateurId);
    Task<AuthResult> DefinirNouveauMotDePasseAsync(Guid utilisateurId, ChangerMotDePasseRequest request);
    Task DemanderReinitialisationAsync(MotDePasseOublieRequest request);
    Task ReinitialiserMotDePasseAsync(ReinitialiserMotDePasseRequest request);
    Task<List<StructureDto>> StructuresAsync(Guid utilisateurId);
    Task<AuthResponse> ChangerStructureAsync(Guid utilisateurId, Guid tenantId);
    Task<AuthResponse> CreerStructureAsync(Guid utilisateurId, CreerStructureRequest request);
    Task<List<PersonneStructuresDto>> PersonnesAutresStructuresAsync(Guid utilisateurId);
    Task DonnerAccesStructureAsync(Guid utilisateurId, DonnerAccesStructureRequest request, Guid? tenantCible = null);
}

public class AuthService : IAuthService
{
    private const int OtpTentativesMax = 5;
    private const int OtpDureeMinutes = 10;
    private const int OtpDelaiRenvoiMinutes = 2;
    private const int AppareilConfianceJours = 30;

    // Hash calculé une fois : sert à égaliser le temps de réponse quand le compte n'existe pas.
    private static readonly string HashFactice = BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString());

    private readonly AppDbContext _db;
    private readonly IJwtService _jwt;
    private readonly JwtSettings _settings;
    private readonly IEmailService _emailService;
    private readonly IHttpContextAccessor _httpContext;
    private readonly ILogger<AuthService> _logger;

    public AuthService(AppDbContext db, IJwtService jwt, IOptions<JwtSettings> options,
        IEmailService emailService, IHttpContextAccessor httpContext, ILogger<AuthService> logger)
    {
        _db = db;
        _jwt = jwt;
        _settings = options.Value;
        _emailService = emailService;
        _httpContext = httpContext;
        _logger = logger;
    }

    // ─── Connexion (étape 1 : mot de passe) ───────────────────────────────────
    public async Task<AuthResponse> LoginAsync(LoginRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.MotDePasse))
            throw new UnauthorizedAccessException("Email ou mot de passe incorrect.");

        var emailNormalise = request.Email.Trim().ToLowerInvariant();

        var utilisateur = await CompteParEmailAsync(emailNormalise);

        // Même message et vérification BCrypt factice : pas d'énumération des comptes par le temps de réponse.
        if (utilisateur is null)
        {
            BCrypt.Net.BCrypt.Verify(request.MotDePasse, HashFactice);
            _logger.LogInformation("Échec de connexion : compte inconnu ou inactif.");
            throw new UnauthorizedAccessException("Email ou mot de passe incorrect.");
        }

        if (!BCrypt.Net.BCrypt.Verify(request.MotDePasse, utilisateur.MotDePasseHash.Trim()))
        {
            _logger.LogInformation("Échec de connexion : mot de passe invalide pour l'utilisateur {UserId}.", utilisateur.Id);
            throw new UnauthorizedAccessException("Email ou mot de passe incorrect.");
        }

        VerifierStatutTenant(utilisateur);

        // Appareil de confiance (validé par OTP il y a moins de 30 jours) → connexion directe
        var deviceId = LireDeviceId();
        if (deviceId is not null)
        {
            // Appareil validé pour n'importe laquelle de ses structures : c'est la même personne
            var ids = (await ComptesLiesAsync(utilisateur)).Select(c => c.Id).ToList();
            var appareilValide = await _db.AppareilsConfiance.AnyAsync(a =>
                ids.Contains(a.UtilisateurId) &&
                a.DeviceId == deviceId &&
                a.DateDerniereValidation > DateTime.UtcNow.AddDays(-AppareilConfianceJours));

            if (appareilValide)
            {
                if (utilisateur.Tenant is not null)
                {
                    await AssurerReferentielTenantAsync(utilisateur.Tenant.Id);
                    await _db.SaveChangesAsync();
                }
                return await EmettreTokensAsync(utilisateur, utilisateur.Tenant);
            }
        }

        // Anti-flood : un seul code toutes les 2 minutes
        // (un code de réinitialisation en cours ne bloque pas la connexion : il est simplement remplacé)
        if (utilisateur.OtpExpireAt.HasValue && utilisateur.OtpCode?.StartsWith(PrefixeCodeReinit) != true &&
            utilisateur.OtpExpireAt > DateTime.UtcNow.AddMinutes(OtpDureeMinutes - OtpDelaiRenvoiMinutes))
            throw new InvalidOperationException("Un code vient d'être envoyé. Patientez deux minutes avant d'en demander un nouveau.");

        var codeOtp = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        utilisateur.OtpCode = codeOtp;
        utilisateur.OtpExpireAt = DateTime.UtcNow.AddMinutes(OtpDureeMinutes);
        utilisateur.OtpTentatives = 0;
        utilisateur.IsOtpValidated = false;
        await _db.SaveChangesAsync();

        // Envoi asynchrone : EmailService ne dépend que d'IConfiguration (pas de DbContext capturé).
        var destinataire = utilisateur.Email;
        var userId = utilisateur.Id;
        _ = Task.Run(async () =>
        {
            try { await _emailService.SendOtpEmailByResendAsync(destinataire, codeOtp); }
            catch (Exception ex) { _logger.LogError(ex, "Échec d'envoi de l'OTP pour l'utilisateur {UserId}.", userId); }
        });

        return new AuthResponse(
            AccessToken: string.Empty,
            RefreshToken: string.Empty,
            ExpireAt: DateTime.UtcNow,
            NomUtilisateur: $"{utilisateur.Prenom} {utilisateur.Nom}",
            Email: utilisateur.Email,
            Role: utilisateur.Role.ToString(),
            TenantId: Guid.Empty,
            NomEntreprise: string.Empty,
            Pays: string.Empty,
            Devise: string.Empty,
            DeviseSymbole: string.Empty,
            TauxTVA: 0,
            RequiresOtp: true,
            Message: "Un code de vérification a été envoyé sur votre boîte mail.",
            DoitChangerMotDePasse: utilisateur.DoitChangerMotDePasse);
    }

    // ─── Connexion (étape 2 : OTP) ────────────────────────────────────────────
    public async Task<AuthResponse> VerifierOtpAsync(VerifyOtpRequest request)
    {
        var emailNormalise = request.Email.Trim().ToLowerInvariant();

        var utilisateur = await CompteParEmailAsync(emailNormalise)
            ?? throw new UnauthorizedAccessException("Code incorrect ou expiré.");

        VerifierStatutTenant(utilisateur);

        if (string.IsNullOrEmpty(utilisateur.OtpCode) ||
            !utilisateur.OtpExpireAt.HasValue || utilisateur.OtpExpireAt < DateTime.UtcNow)
            throw new UnauthorizedAccessException("Le code a expiré. Demandez-en un nouveau.");

        if (utilisateur.OtpTentatives >= OtpTentativesMax)
            throw new UnauthorizedAccessException("Trop de tentatives. Demandez un nouveau code.");

        var codeOk = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(utilisateur.OtpCode),
            Encoding.UTF8.GetBytes((request.CodeOtp ?? string.Empty).Trim()));

        if (!codeOk)
        {
            utilisateur.OtpTentatives++;
            var restantes = OtpTentativesMax - utilisateur.OtpTentatives;
            if (restantes <= 0)
            {
                utilisateur.OtpCode = null;
                utilisateur.OtpExpireAt = null;
            }
            await _db.SaveChangesAsync();

            throw new UnauthorizedAccessException(restantes > 0
                ? $"Code incorrect. {restantes} tentative(s) restante(s)."
                : "Trop de tentatives. Demandez un nouveau code.");
        }

        // Mémorisation de l'appareil de confiance
        var deviceId = LireDeviceId();
        if (deviceId is not null)
        {
            var appareil = await _db.AppareilsConfiance
                .FirstOrDefaultAsync(a => a.UtilisateurId == utilisateur.Id && a.DeviceId == deviceId);

            if (appareil is null)
                _db.AppareilsConfiance.Add(new AppareilConfiance
                {
                    UtilisateurId = utilisateur.Id,
                    DeviceId = deviceId,
                    DateDerniereValidation = DateTime.UtcNow
                });
            else
                appareil.DateDerniereValidation = DateTime.UtcNow;
        }

        utilisateur.OtpCode = null;
        utilisateur.OtpExpireAt = null;
        utilisateur.OtpTentatives = 0;
        utilisateur.IsOtpValidated = true;

        if (utilisateur.Tenant is not null)
            await AssurerReferentielTenantAsync(utilisateur.Tenant.Id);

        await _db.SaveChangesAsync();

        return await EmettreTokensAsync(utilisateur, utilisateur.Tenant);
    }

    // ─── Inscription d'un tenant (réservée au SuperAdmin côté contrôleur) ─────
    public async Task<AuthResponse> RegisterTenantAsync(RegisterTenantRequest request)
    {
        var emailNormalise = request.Email.Trim().ToLowerInvariant();
        ValiderRobustesseMotDePasse(request.MotDePasse);

        var pays = await _db.Pays.FirstOrDefaultAsync(p => p.Id == request.PaysId && p.EstActif)
            ?? throw new KeyNotFoundException("Pays introuvable. Consultez GET /api/pays.");

        if (await _db.Utilisateurs.IgnoreQueryFilters().AnyAsync(u => u.Email.ToLower() == emailNormalise))
            throw new InvalidOperationException("Cet email est déjà utilisé.");

        var slug = GenererSlug(request.NomEntreprise);
        if (await _db.Tenants.AnyAsync(t => t.SlugUnique == slug))
            slug = $"{slug}-{Guid.NewGuid().ToString()[..4]}";

        var tenantId = Guid.NewGuid();

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var tenant = new Tenant
        {
            Id = tenantId,
            Nom = request.NomEntreprise.Trim(),
            SlugUnique = slug,
            Email = emailNormalise,
            PaysId = pays.Id,
            Pays = pays,
            DeviseBase = pays.DeviseCode,
            TauxTVA = pays.TauxTVAStandard,
            PlanComptableCode = "OHADA",
            Plan = PlanAbonnement.Trial,
            AbonnementExpireAt = DateTime.UtcNow.AddDays(AbonnementConstants.DureeEssaiJours),
            EstActif = true,
        };
        _db.Tenants.Add(tenant);

        var admin = new Utilisateur
        {
            TenantId = tenantId,
            Nom = request.NomAdministrateur.Trim(),
            Prenom = request.PrenomAdministrateur.Trim(),
            Email = emailNormalise,
            MotDePasseHash = BCrypt.Net.BCrypt.HashPassword(request.MotDePasse),
            Role = RoleUtilisateur.AdminTenant,
            EstActif = true,
            DoitChangerMotDePasse = true, // créé par le SuperAdmin : mot de passe temporaire
        };
        _db.Utilisateurs.Add(admin);

        _db.ClassesComptables.AddRange(ClassesOhadaParDefaut(tenantId));
        _db.CompteComptables.AddRange(PlanComptableOhadaSeed.GenererPourTenant(tenantId));
        _db.Exercices.Add(NouvelExercice(tenantId, DateTime.Today.Year));

        await _db.SaveChangesAsync();
        await transaction.CommitAsync();

        return await EmettreTokensAsync(admin, tenant);
    }

    // ─── Refresh (rotation : chaque refresh token n'est utilisable qu'une fois) ───
    public async Task<AuthResponse> RefreshTokenAsync(RefreshTokenRequest request)
    {
        const string sessionExpiree = "Session expirée. Reconnectez-vous.";

        if (string.IsNullOrWhiteSpace(request.AccessToken) || string.IsNullOrWhiteSpace(request.RefreshToken))
            throw new UnauthorizedAccessException("Session invalide.");

        var principal = _jwt.ValiderToken(request.AccessToken);
        if (principal is null)
        {
            _logger.LogWarning("Refresh refusé : access token illisible ou signature invalide (clé JWT changée ?).");
            throw new UnauthorizedAccessException("Session invalide.");
        }

        if (!Guid.TryParse(principal.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value, out var utilisateurId))
            throw new UnauthorizedAccessException("Session invalide.");

        var utilisateur = await _db.Utilisateurs
            .IgnoreQueryFilters()
            .Include(u => u.Tenant!).ThenInclude(t => t.Pays)
            .FirstOrDefaultAsync(u => u.Id == utilisateurId);

        if (utilisateur is null)
        {
            _logger.LogWarning("Refresh refusé : utilisateur {UserId} absent de cette base (jeton émis par un autre environnement ?).", utilisateurId);
            throw new UnauthorizedAccessException(sessionExpiree);
        }

        if (utilisateur.IsDeleted || !utilisateur.EstActif)
        {
            _logger.LogWarning("Refresh refusé : utilisateur {UserId} supprimé ou désactivé.", utilisateurId);
            throw new UnauthorizedAccessException(sessionExpiree);
        }

        var hashRecu = _jwt.HacherRefreshToken(request.RefreshToken);
        var hashOk = !string.IsNullOrEmpty(utilisateur.RefreshToken)
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(utilisateur.RefreshToken), Encoding.UTF8.GetBytes(hashRecu));

        if (!hashOk)
        {
            _logger.LogWarning("Refresh refusé : refresh token inconnu pour {UserId} (déjà utilisé, ancien format non haché, ou session ouverte ailleurs).", utilisateurId);
            throw new UnauthorizedAccessException(sessionExpiree);
        }

        if (utilisateur.RefreshTokenExpireAt < DateTime.UtcNow)
        {
            _logger.LogInformation("Refresh refusé : refresh token expiré pour {UserId}.", utilisateurId);
            throw new UnauthorizedAccessException(sessionExpiree);
        }

        VerifierStatutTenant(utilisateur, pourRefresh: true);

        return await EmettreTokensAsync(utilisateur, utilisateur.Tenant);
    }
    public async Task LogoutAsync(Guid utilisateurId)
    {
        var utilisateur = await _db.Utilisateurs.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == utilisateurId);
        if (utilisateur is null) return;

        utilisateur.RefreshToken = null;
        utilisateur.RefreshTokenExpireAt = null;
        await _db.SaveChangesAsync();
    }

    // ─── Changement de mot de passe : renvoie une nouvelle session sans pwd_change ───
    public async Task<AuthResult> DefinirNouveauMotDePasseAsync(Guid utilisateurId, ChangerMotDePasseRequest request)
    {
        var utilisateur = await _db.Utilisateurs
            .IgnoreQueryFilters()
            .Include(u => u.Tenant!).ThenInclude(t => t.Pays)
            .FirstOrDefaultAsync(u => u.Id == utilisateurId && !u.IsDeleted && u.EstActif);

        if (utilisateur is null)
            return AuthResult.Failure("Utilisateur introuvable.");

        if (!BCrypt.Net.BCrypt.Verify(request.AncienMotDePasseOuCode, utilisateur.MotDePasseHash))
            return AuthResult.Failure("Le mot de passe actuel est incorrect.");

        if (request.NouveauMotDePasse == request.AncienMotDePasseOuCode)
            return AuthResult.Failure("Le nouveau mot de passe doit être différent de l'ancien.");

        try { ValiderRobustesseMotDePasse(request.NouveauMotDePasse); }
        catch (ArgumentException ex) { return AuthResult.Failure(ex.Message); }

        // Même mot de passe dans toutes ses structures
        var hash = BCrypt.Net.BCrypt.HashPassword(request.NouveauMotDePasse);
        foreach (var compte in await ComptesLiesAsync(utilisateur))
        {
            compte.MotDePasseHash = hash;
            compte.DoitChangerMotDePasse = false;
        }
        await _db.SaveChangesAsync();

        var resultat = AuthResult.Success("Mot de passe mis à jour avec succès.");
        resultat.Session = await EmettreTokensAsync(utilisateur, utilisateur.Tenant); // remplace l'ancienne session
        return resultat;
    }

    // ─── Mot de passe oublié ──────────────────────────────────────────────────
    // Le code est rangé dans OtpCode avec le préfixe « R: » : il ne peut donc jamais servir
    // de code de connexion (verify-otp compare le code saisi tel quel), et inversement.
    private const string PrefixeCodeReinit = "R:";
    private const int ReinitDureeMinutes = 15;

    public async Task DemanderReinitialisationAsync(MotDePasseOublieRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email)) return;
        var emailNormalise = request.Email.Trim().ToLowerInvariant();

        var utilisateur = await CompteParEmailAsync(emailNormalise);

        // Réponse identique que le compte existe ou non : pas d'énumération des adresses.
        if (utilisateur is null)
        {
            _logger.LogInformation("Mot de passe oublié : compte inconnu ou inactif.");
            return;
        }

        // Anti-flood : un code toutes les 2 minutes au plus (même règle que la connexion)
        if (utilisateur.OtpExpireAt.HasValue &&
            utilisateur.OtpExpireAt > DateTime.UtcNow.AddMinutes(ReinitDureeMinutes - OtpDelaiRenvoiMinutes) &&
            utilisateur.OtpCode?.StartsWith(PrefixeCodeReinit) == true)
            return;

        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        utilisateur.OtpCode = PrefixeCodeReinit + code;
        utilisateur.OtpExpireAt = DateTime.UtcNow.AddMinutes(ReinitDureeMinutes);
        utilisateur.OtpTentatives = 0;
        utilisateur.IsOtpValidated = false;
        await _db.SaveChangesAsync();

        var destinataire = utilisateur.Email;
        var prenom = utilisateur.Prenom;
        var userId = utilisateur.Id;
        _ = Task.Run(async () =>
        {
            try
            {
                await _emailService.SendEmailAsync(destinataire, $"[{code}] Réinitialisation de votre mot de passe Finama",
                    MailCodeReinitialisation(prenom, code));
            }
            catch (Exception ex) { _logger.LogError(ex, "Échec d'envoi du code de réinitialisation pour {UserId}.", userId); }
        });
    }

    public async Task ReinitialiserMotDePasseAsync(ReinitialiserMotDePasseRequest request)
    {
        const string Invalide = "Code incorrect ou expiré. Demandez un nouveau code.";
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Code))
            throw new UnauthorizedAccessException(Invalide);

        ValiderRobustesseMotDePasse(request.NouveauMotDePasse); // ArgumentException → 400

        var emailNormalise = request.Email.Trim().ToLowerInvariant();
        var utilisateur = await CompteParEmailAsync(emailNormalise)
            ?? throw new UnauthorizedAccessException(Invalide);

        if (utilisateur.OtpCode is null || !utilisateur.OtpCode.StartsWith(PrefixeCodeReinit)
            || !utilisateur.OtpExpireAt.HasValue || utilisateur.OtpExpireAt < DateTime.UtcNow)
            throw new UnauthorizedAccessException(Invalide);

        if (utilisateur.OtpTentatives >= OtpTentativesMax)
            throw new UnauthorizedAccessException("Trop de tentatives. Demandez un nouveau code.");

        var codeOk = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(utilisateur.OtpCode),
            Encoding.UTF8.GetBytes(PrefixeCodeReinit + request.Code.Trim()));

        if (!codeOk)
        {
            utilisateur.OtpTentatives++;
            var restantes = OtpTentativesMax - utilisateur.OtpTentatives;
            if (restantes <= 0) { utilisateur.OtpCode = null; utilisateur.OtpExpireAt = null; }
            await _db.SaveChangesAsync();
            throw new UnauthorizedAccessException(restantes > 0
                ? $"Code incorrect. {restantes} tentative(s) restante(s)."
                : "Trop de tentatives. Demandez un nouveau code.");
        }

        utilisateur.OtpCode = null;
        utilisateur.OtpExpireAt = null;
        utilisateur.OtpTentatives = 0;
        // Même mot de passe dans toutes ses structures ; déconnecte les sessions ouvertes avec l'ancien
        var nouveauHash = BCrypt.Net.BCrypt.HashPassword(request.NouveauMotDePasse);
        foreach (var compte in await ComptesLiesAsync(utilisateur))
        {
            compte.MotDePasseHash = nouveauHash;
            compte.DoitChangerMotDePasse = false;
            compte.RefreshToken = null;
            compte.RefreshTokenExpireAt = null;
        }
        await _db.SaveChangesAsync();

        _logger.LogInformation("Mot de passe réinitialisé par e-mail pour l'utilisateur {UserId}.", utilisateur.Id);
    }

    private static string MailCodeReinitialisation(string prenom, string code)
    {
        var p = System.Net.WebUtility.HtmlEncode(prenom ?? "");
        return $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:auto;color:#1f2937">
              <h2 style="color:#0f766e">Réinitialisation du mot de passe</h2>
              <p>Bonjour {p},</p>
              <p>Voici votre code pour choisir un nouveau mot de passe Finama :</p>
              <p style="font-size:32px;font-weight:700;letter-spacing:8px;background:#f0fdfa;border-radius:8px;padding:14px;text-align:center;color:#0f766e">{code}</p>
              <p>Ce code est valable <b>{ReinitDureeMinutes} minutes</b>.</p>
              <p style="font-size:13px;color:#6b7280">Vous n'avez rien demandé ? Ignorez cet e-mail : votre mot de passe actuel reste valable.</p>
              <p>L'équipe Finama</p>
            </div>
            """;
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    // ─── Plusieurs structures ─────────────────────────────────────────────────
    private const int StructuresMax = 10;

    /// <summary>
    /// Compte à utiliser pour un e-mail. Une personne qui a plusieurs structures a un compte par structure
    /// (même e-mail, même mot de passe) : on prend une structure utilisable, la dernière où elle s'est connectée.
    /// </summary>
    private async Task<Utilisateur?> CompteParEmailAsync(string emailNormalise)
    {
        var comptes = await _db.Utilisateurs
            .IgnoreQueryFilters()
            .Include(u => u.Tenant!).ThenInclude(t => t.Pays)
            .Where(u => u.Email.ToLower() == emailNormalise && !u.IsDeleted && u.EstActif)
            .ToListAsync();

        return comptes
            .OrderByDescending(u => u.Tenant is { EstActif: true } t && t.AccesOuvert(DateTime.UtcNow))
            .ThenByDescending(u => u.DerniereConnexionAt ?? DateTime.MinValue)
            .ThenBy(u => u.CreatedAt)
            .FirstOrDefault();
    }

    /// <summary>Tous les comptes de la même personne (elle-même comprise), dans toutes ses structures.</summary>
    private async Task<List<Utilisateur>> ComptesLiesAsync(Utilisateur utilisateur)
    {
        var compte = utilisateur.CompteId ?? utilisateur.Id;
        var liste = await _db.Utilisateurs.IgnoreQueryFilters()
            .Include(u => u.Tenant!).ThenInclude(t => t.Pays)
            .Where(u => (u.Id == compte || u.CompteId == compte) && !u.IsDeleted)
            .ToListAsync();
        if (!liste.Any(u => u.Id == utilisateur.Id)) liste.Add(utilisateur);
        return liste;
    }

    private async Task<Utilisateur> UtilisateurActifAsync(Guid utilisateurId)
        => await _db.Utilisateurs.IgnoreQueryFilters()
               .Include(u => u.Tenant!).ThenInclude(t => t.Pays)
               .FirstOrDefaultAsync(u => u.Id == utilisateurId && !u.IsDeleted && u.EstActif)
           ?? throw new UnauthorizedAccessException("Session invalide.");

    public async Task<List<StructureDto>> StructuresAsync(Guid utilisateurId)
    {
        var utilisateur = await UtilisateurActifAsync(utilisateurId);
        return (await ComptesLiesAsync(utilisateur))
            .Where(u => u.EstActif && u.Tenant is not null)
            .OrderBy(u => u.Tenant!.Nom)
            .Select(u => new StructureDto(u.Tenant!.Id, u.Tenant.Nom, u.Tenant.Pays?.Nom ?? "", u.Role.ToString(),
                u.Id == utilisateur.Id,
                u.Tenant.EstActif && u.Tenant.AccesOuvert(DateTime.UtcNow),
                u.Tenant.AbonnementExpireAt))
            .ToList();
    }

    /// <summary>Passe dans une autre de ses structures : nouvelle session, sans mot de passe ni code (même personne).</summary>
    public async Task<AuthResponse> ChangerStructureAsync(Guid utilisateurId, Guid tenantId)
    {
        var utilisateur = await UtilisateurActifAsync(utilisateurId);
        var cible = (await ComptesLiesAsync(utilisateur))
            .FirstOrDefault(u => u.TenantId == tenantId && u.EstActif)
            ?? throw new UnauthorizedAccessException("Vous n'avez pas accès à cette structure.");

        VerifierStatutTenant(cible);
        await AssurerReferentielTenantAsync(tenantId);
        _logger.LogInformation("Changement de structure : utilisateur {De} → {Vers} (entreprise {Tenant}).", utilisateur.Id, cible.Id, tenantId);
        return await EmettreTokensAsync(cible, cible.Tenant);
    }

    /// <summary>
    /// Le gérant crée lui-même une nouvelle structure : entreprise séparée (données, utilisateurs, abonnement propres,
    /// période d'essai comme une nouvelle inscription), dont il devient administrateur avec le même e-mail et mot de passe.
    /// </summary>
    public async Task<AuthResponse> CreerStructureAsync(Guid utilisateurId, CreerStructureRequest request)
    {
        var utilisateur = await UtilisateurActifAsync(utilisateurId);
        if (utilisateur.Role != RoleUtilisateur.AdminTenant || utilisateur.Tenant is null)
            throw new InvalidOperationException("Seul le gérant peut créer une nouvelle structure.");

        var nom = (request.NomEntreprise ?? "").Trim();
        if (nom.Length < 2 || nom.Length > 150)
            throw new ArgumentException("Nom de la structure : entre 2 et 150 caractères.");

        var comptes = await ComptesLiesAsync(utilisateur);
        if (comptes.Count >= StructuresMax)
            throw new InvalidOperationException($"Limite de {StructuresMax} structures atteinte. Contactez le support Finama.");
        if (comptes.Any(c => c.Tenant is not null && string.Equals(c.Tenant.Nom.Trim(), nom, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Vous avez déjà une structure avec ce nom.");

        var pays = await _db.Pays.FirstOrDefaultAsync(p => p.Id == request.PaysId && p.EstActif)
            ?? throw new KeyNotFoundException("Pays introuvable.");

        var slug = GenererSlug(nom);
        if (await _db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.SlugUnique == slug))
            slug = $"{slug}-{Guid.NewGuid().ToString()[..4]}";

        // Abonnement du groupe : un seul essai gratuit par client et une échéance commune.
        // La nouvelle structure reprend la formule, l'échéance et les modules de la structure de référence
        // (abonnement payant d'abord, puis échéance la plus lointaine). Essai en cours : elle suit cet essai.
        var reference = comptes.Select(c => c.Tenant).Append(utilisateur.Tenant)
            .Where(t => t is not null && !t.IsDeleted && t.EstActif).Select(t => t!)
            .OrderByDescending(t => t.Plan != PlanAbonnement.Trial)
            .ThenByDescending(t => t.AbonnementExpireAt ?? DateTime.MaxValue)
            .FirstOrDefault();

        var tenantId = Guid.NewGuid();
        await using var transaction = await _db.Database.BeginTransactionAsync();

        var tenant = new Tenant
        {
            Id = tenantId,
            Nom = nom,
            SlugUnique = slug,
            Email = utilisateur.Email,
            PaysId = pays.Id,
            Pays = pays,
            DeviseBase = pays.DeviseCode,
            TauxTVA = pays.TauxTVAStandard,
            PlanComptableCode = "OHADA",
            Plan = reference?.Plan ?? PlanAbonnement.Trial,
            AbonnementExpireAt = reference is null ? DateTime.UtcNow.AddDays(AbonnementConstants.DureeEssaiJours) : reference.AbonnementExpireAt,
            Modules = reference?.Modules ?? ModuleFinama.Tous,
            EssaiProJusquau = reference?.EssaiProJusquau,
            JoursGrace = reference?.JoursGrace ?? AbonnementConstants.JoursGraceDefaut,
            EstActif = true,
        };
        _db.Tenants.Add(tenant);

        var admin = new Utilisateur
        {
            TenantId = tenantId,
            Nom = utilisateur.Nom,
            Prenom = utilisateur.Prenom,
            Email = utilisateur.Email,
            MotDePasseHash = utilisateur.MotDePasseHash,
            Role = RoleUtilisateur.AdminTenant,
            EstActif = true,
            DoitChangerMotDePasse = false,
            CompteId = utilisateur.CompteId ?? utilisateur.Id,
        };
        _db.Utilisateurs.Add(admin);
        utilisateur.CompteId ??= utilisateur.Id;   // le compte d'origine devient la référence du groupe

        // Création déléguée : un administrateur qui n'est pas le gérant principal crée la structure →
        // elle est aussi donnée au gérant principal (le plus ancien administrateur), qui la voit dans « Mes structures »
        var principal = await GerantPrincipalAsync(utilisateur.TenantId!.Value);
        if (principal is not null && (principal.CompteId ?? principal.Id) != (utilisateur.CompteId ?? utilisateur.Id))
        {
            _db.Utilisateurs.Add(CopieDansStructure(principal, tenantId, RoleUtilisateur.AdminTenant));
            principal.CompteId ??= principal.Id;
        }

        _db.ClassesComptables.AddRange(ClassesOhadaParDefaut(tenantId));
        _db.CompteComptables.AddRange(PlanComptableOhadaSeed.GenererPourTenant(tenantId));
        _db.Exercices.Add(NouvelExercice(tenantId, DateTime.Today.Year));

        await _db.SaveChangesAsync();
        await transaction.CommitAsync();

        _logger.LogInformation("Nouvelle structure {Tenant} « {Nom} » créée par l'utilisateur {UserId}.", tenantId, nom, utilisateur.Id);
        return await EmettreTokensAsync(admin, tenant);
    }

    /// <summary>Gérant principal d'une structure : son plus ancien administrateur actif.</summary>
    private Task<Utilisateur?> GerantPrincipalAsync(Guid tenantId)
        => _db.Utilisateurs.IgnoreQueryFilters()
            .Where(u => u.TenantId == tenantId && u.Role == RoleUtilisateur.AdminTenant && u.EstActif && !u.IsDeleted)
            .OrderBy(u => u.CreatedAt)
            .FirstOrDefaultAsync();

    /// <summary>Compte de la même personne dans une autre structure (même e-mail, même mot de passe, comptes reliés).</summary>
    private static Utilisateur CopieDansStructure(Utilisateur source, Guid tenantId, RoleUtilisateur role) => new()
    {
        TenantId = tenantId,
        Nom = source.Nom,
        Prenom = source.Prenom,
        Email = source.Email,
        MotDePasseHash = source.MotDePasseHash,
        Role = role,
        EstActif = true,
        DoitChangerMotDePasse = source.DoitChangerMotDePasse,
        CompteId = source.CompteId ?? source.Id,
    };

    private static readonly RoleUtilisateur[] RolesAttribuables =
    [
        RoleUtilisateur.AdminTenant, RoleUtilisateur.Comptable, RoleUtilisateur.Collaborateur, RoleUtilisateur.Lecture,
        RoleUtilisateur.Commercial, RoleUtilisateur.Caissier, RoleUtilisateur.Magasinier
    ];

    /// <summary>
    /// Personnes des autres structures où l'utilisateur est administrateur, qui n'ont pas encore accès à la structure actuelle.
    /// Clé : un compte (une personne), même si elle est dans plusieurs de ces structures.
    /// </summary>
    private async Task<(Utilisateur Moi, List<(Utilisateur Personne, List<string> Structures)> Candidats)> CandidatsAccesAsync(Guid utilisateurId, Guid? tenantCible = null)
    {
        var moi = await UtilisateurActifAsync(utilisateurId);
        var liesAdmin = (await ComptesLiesAsync(moi))
            .Where(c => c.EstActif && c.Role == RoleUtilisateur.AdminTenant && c.TenantId is not null).ToList();
        // Structure qui reçoit l'accès : l'actuelle, ou une autre de mes structures (page « Accès » de la vue d'ensemble)
        var courant = tenantCible ?? moi.TenantId;
        if (courant is null || !liesAdmin.Any(c => c.TenantId == courant))
            throw new InvalidOperationException("Seul un administrateur de la structure peut donner des accès.");

        var mesStructures = liesAdmin
            .Where(c => c.TenantId != courant)
            .Select(c => c.TenantId!.Value).ToList();
        if (mesStructures.Count == 0) return (moi, []);

        var personnes = await _db.Utilisateurs.IgnoreQueryFilters()
            .Include(u => u.Tenant)
            .Where(u => u.TenantId != null && mesStructures.Contains(u.TenantId.Value) && u.EstActif && !u.IsDeleted
                        && u.Role != RoleUtilisateur.SuperAdmin && u.Role != RoleUtilisateur.Support)
            .ToListAsync();

        var dejaIci = (await _db.Utilisateurs.IgnoreQueryFilters()
                .Where(u => u.TenantId == courant && !u.IsDeleted)
                .Select(u => new { u.Id, u.CompteId, u.Email }).ToListAsync());
        var comptesIci = dejaIci.Select(u => u.CompteId ?? u.Id).ToHashSet();
        var emailsIci = dejaIci.Select(u => u.Email.ToLower()).ToHashSet();

        var candidats = personnes
            .Where(p => !comptesIci.Contains(p.CompteId ?? p.Id) && !emailsIci.Contains(p.Email.ToLower()))
            .GroupBy(p => p.CompteId ?? p.Id)
            .Select(g => (g.OrderBy(p => p.CreatedAt).First(), g.Select(p => p.Tenant?.Nom ?? "").Distinct().ToList()))
            .ToList();
        return (moi, candidats);
    }

    public async Task<List<PersonneStructuresDto>> PersonnesAutresStructuresAsync(Guid utilisateurId)
    {
        var (_, candidats) = await CandidatsAccesAsync(utilisateurId);
        return candidats
            .OrderBy(c => c.Personne.Nom).ThenBy(c => c.Personne.Prenom)
            .Select(c => new PersonneStructuresDto(c.Personne.Id, c.Personne.NomComplet, c.Personne.Email,
                string.Join(", ", c.Structures), c.Personne.Role.ToString()))
            .ToList();
    }

    /// <summary>
    /// Donne à une personne d'une autre structure du gérant l'accès à la structure actuelle, avec le rôle choisi.
    /// Elle garde son e-mail et son mot de passe, et voit la structure dans « Mes structures ».
    /// </summary>
    public async Task DonnerAccesStructureAsync(Guid utilisateurId, DonnerAccesStructureRequest request, Guid? tenantCible = null)
    {
        if (!Enum.TryParse<RoleUtilisateur>(request.Role, out var role) || !RolesAttribuables.Contains(role))
            throw new ArgumentException("Rôle invalide.");

        var (moi, candidats) = await CandidatsAccesAsync(utilisateurId, tenantCible);
        var tenantId = tenantCible ?? moi.TenantId!.Value;
        // La personne peut être désignée par n'importe lequel de ses comptes (même compte relié ou même e-mail)
        var demande = await _db.Utilisateurs.IgnoreQueryFilters().Where(u => u.Id == request.UtilisateurId)
            .Select(u => new { Cle = u.CompteId ?? u.Id, Email = u.Email.ToLower() }).FirstOrDefaultAsync();
        var cible = candidats.Select(c => c.Personne).FirstOrDefault(p => p.Id == request.UtilisateurId
                || (demande != null && ((p.CompteId ?? p.Id) == demande.Cle || p.Email.ToLower() == demande.Email)))
            ?? throw new InvalidOperationException("Cette personne n'est pas dans une de vos structures, ou elle a déjà accès à celle-ci.");

        // Accès retiré plus tôt (ligne supprimée, même e-mail) : on la réactive, l'index unique (entreprise, e-mail) interdit un doublon
        var ancienne = await _db.Utilisateurs.IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.TenantId == tenantId && u.IsDeleted && u.Email.ToLower() == cible.Email.ToLower());
        if (ancienne is not null)
        {
            ancienne.IsDeleted = false;
            ancienne.EstActif = true;
            ancienne.Role = role;
            ancienne.ProfilId = null;
            ancienne.Nom = cible.Nom;
            ancienne.Prenom = cible.Prenom;
            ancienne.MotDePasseHash = cible.MotDePasseHash;
            ancienne.DoitChangerMotDePasse = cible.DoitChangerMotDePasse;
            ancienne.CompteId = cible.CompteId ?? cible.Id;
        }
        else
            _db.Utilisateurs.Add(CopieDansStructure(cible, tenantId, role));
        cible.CompteId ??= cible.Id;
        await _db.SaveChangesAsync();
        _logger.LogInformation("Accès à l'entreprise {Tenant} donné à l'utilisateur {Cible} par {Admin}.", tenantId, cible.Id, moi.Id);
    }

    private async Task<AuthResponse> EmettreTokensAsync(Utilisateur utilisateur, Tenant? tenant)
    {
        var accessToken = _jwt.GenererAccessToken(utilisateur, tenant);
        var refreshToken = _jwt.GenererRefreshToken();

        utilisateur.RefreshToken = _jwt.HacherRefreshToken(refreshToken); // seul le hash est persisté
        utilisateur.RefreshTokenExpireAt = DateTime.UtcNow.AddDays(_settings.RefreshTokenDureeJours);
        utilisateur.DerniereConnexionAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        return new AuthResponse(
            AccessToken: accessToken,
            RefreshToken: refreshToken,
            ExpireAt: DateTime.UtcNow.AddMinutes(_settings.AccessTokenDureeMinutes),
            NomUtilisateur: $"{utilisateur.Prenom} {utilisateur.Nom}",
            Email: utilisateur.Email,
            Role: utilisateur.Role.ToString(),
            TenantId: tenant?.Id ?? Guid.Empty,
            NomEntreprise: tenant?.Nom ?? "SaaS Admin",
            Pays: tenant?.Pays?.Nom ?? "Global",
            Devise: tenant?.DeviseBase ?? "XOF",
            DeviseSymbole: tenant?.Pays?.DeviseSymbole ?? "FCFA",
            TauxTVA: tenant?.TauxTVA ?? 0,
            RequiresOtp: false,
            Message: null,
            DoitChangerMotDePasse: utilisateur.DoitChangerMotDePasse);
    }

    private static void VerifierStatutTenant(Utilisateur utilisateur, bool pourRefresh = false)
    {
        if (RolesPlateforme.Est(utilisateur.Role)) return;   // équipe Finama : pas d'entreprise

        var tenant = utilisateur.Tenant;
        if (tenant is null || !tenant.EstActif)
            throw new UnauthorizedAccessException("Le compte de votre entreprise est désactivé ou suspendu.");

        // Délai de grâce : l'accès reste ouvert quelques jours après l'échéance (bandeau rouge dans l'application)
        if (!tenant.AccesOuvert(DateTime.UtcNow))
        {
            const string msg = "Votre abonnement Finama a expiré. Contactez votre administrateur.";
            if (pourRefresh) throw new UnauthorizedAccessException(msg);
            throw new InvalidOperationException(msg);
        }
    }

    private string? LireDeviceId()
    {
        var valeur = _httpContext.HttpContext?.Request.Headers["X-Device-Id"].ToString();
        // Un DeviceId valide est un GUID généré par le navigateur ; on ignore toute autre valeur.
        return Guid.TryParse(valeur, out var id) ? id.ToString() : null;
    }

    /// <summary>Crée classes et exercice courant s'ils manquent (anciens tenants). Ne sauvegarde pas.</summary>
    private async Task AssurerReferentielTenantAsync(Guid tenantId)
    {
        if (!await _db.ClassesComptables.IgnoreQueryFilters().AnyAsync(c => c.TenantId == tenantId))
            _db.ClassesComptables.AddRange(ClassesOhadaParDefaut(tenantId));

        var annee = DateTime.Today.Year;
        if (!await _db.Exercices.IgnoreQueryFilters().AnyAsync(e => e.TenantId == tenantId && e.Annee == annee && !e.IsDeleted))
            _db.Exercices.Add(NouvelExercice(tenantId, annee));
    }

    private static List<ClasseComptable> ClassesOhadaParDefaut(Guid tenantId) =>
    [
        new() { Numero = 1, Libelle = "Capitaux", TenantId = tenantId },
        new() { Numero = 2, Libelle = "Immobilisations", TenantId = tenantId },
        new() { Numero = 3, Libelle = "Stocks", TenantId = tenantId },
        new() { Numero = 4, Libelle = "Tiers", TenantId = tenantId },
        new() { Numero = 5, Libelle = "Trésorerie", TenantId = tenantId },
        new() { Numero = 6, Libelle = "Charges", TenantId = tenantId },
        new() { Numero = 7, Libelle = "Produits", TenantId = tenantId },
    ];

    private static ExerciceComptable NouvelExercice(Guid tenantId, int annee) => new()
    {
        TenantId = tenantId,
        Annee = annee,
        Libelle = $"Exercice {annee}",
        DateDebut = new DateTime(annee, 1, 1),
        DateFin = new DateTime(annee, 12, 31),
        EstCloture = false
    };

    private static void ValiderRobustesseMotDePasse(string motDePasse)
    {
        if (string.IsNullOrWhiteSpace(motDePasse) || motDePasse.Length < 10
            || !Regex.IsMatch(motDePasse, "[A-Za-z]") || !Regex.IsMatch(motDePasse, "[0-9]"))
            throw new ArgumentException("Le mot de passe doit contenir au moins 10 caractères, dont des lettres et des chiffres.");
    }

    private static string GenererSlug(string nom)
    {
        var normalise = nom.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sansAccents = new string(normalise
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray());
        return Regex.Replace(sansAccents, "[^a-z0-9]+", "-").Trim('-');
    }
}
