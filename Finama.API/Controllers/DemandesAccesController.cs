using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DemandesAccesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAuthService _authService;
    private readonly IEmailService _emailService;
    private readonly IConfiguration _config;
    private readonly ILogger<DemandesAccesController> _log;

    public DemandesAccesController(AppDbContext db, IAuthService authService, IEmailService emailService,
        IConfiguration config, ILogger<DemandesAccesController> log)
    {
        _db = db;
        _authService = authService;
        _emailService = emailService;
        _config = config;
        _log = log;
    }

    /// <summary>
    /// Endpoint public appelé par le formulaire de la landing page.
    /// </summary>
    [HttpPost("soumettre")]
    [AllowAnonymous]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimits.Public)] // 5 demandes / 10 min / IP
    public async Task<IActionResult> SoumettreDemande([FromBody] CreerDemandeAccesRequest request)
    {
        var emailNormalise = request.Email.Trim().ToLower();

        // 1. Vérification si une demande ou un utilisateur existe déjà
        var existeDeja = await _db.DemandesAcces
            .AnyAsync(d => d.Email.ToLower() == emailNormalise && d.Statut == StatutDemandeAcces.EnAttente);

        if (existeDeja)
            return BadRequest(new { message = "Une demande d'accès avec cet e-mail est déjà en cours de traitement." });

        var pays = await _db.Pays.FindAsync(request.PaysId);
        if (pays is null)
            return BadRequest(new { message = "Le pays sélectionné est invalide." });

        // 2. Enregistrement de la demande
        var demande = new DemandeAcces
        {
            NomEntreprise = request.NomEntreprise.Trim(),
            NomContact = request.NomContact.Trim(),
            PrenomContact = request.PrenomContact.Trim(),
            Email = emailNormalise,
            Telephone = request.Telephone.Trim(),
            PaysId = request.PaysId,
            Message = request.Message,
            Statut = StatutDemandeAcces.EnAttente,
            DateDemande = DateTime.UtcNow
        };

        _db.DemandesAcces.Add(demande);
        await _db.SaveChangesAsync();

        // 3. Notifications e-mail (fire-and-forget) : l'équipe Finama et le prospect.
        //    Les destinataires sont lus maintenant : le DbContext ne survit pas à la requête.
        var destinataires = await ObtenirEmailsAdministrateursAsync();
        var urlTraitement = $"{(_config["App:UrlWeb"] ?? "https://app.finamaweb.com").TrimEnd('/')}/superadmin/demandes-acces";
        var (sujetAdmin, corpsAdmin) = MailNouvelleDemande(demande, pays.Nom, urlTraitement);
        var (sujetProspect, corpsProspect) = MailAccuseReception(demande);

        _ = Task.Run(async () =>
        {
            if (destinataires.Count == 0)
                _log.LogWarning("Demande d'accès {Entreprise} : aucun administrateur à prévenir.", demande.NomEntreprise);

            foreach (var email in destinataires)
            {
                try { await _emailService.SendEmailAsync(email, sujetAdmin, corpsAdmin); }
                catch (Exception ex) { _log.LogError(ex, "Demande d'accès : échec de la notification à {Email}", email); }
            }

            try { await _emailService.SendEmailAsync(demande.Email, sujetProspect, corpsProspect); }
            catch (Exception ex) { _log.LogError(ex, "Demande d'accès : échec de l'accusé de réception à {Email}", demande.Email); }
        });

        return Ok(new { message = "Votre demande d'accès a été soumise avec succès." });
    }

    /// <summary>
    /// Liste des demandes reçues (Espace SuperAdmin Finama)
    /// </summary>
    [HttpGet]
    [Authorize(Roles = RolesPlateforme.Equipe)]
    public async Task<IActionResult> ObtenirDemandes([FromQuery] StatutDemandeAcces? statut)
    {
        var query = _db.DemandesAcces.Include(d => d.Pays).AsQueryable();

        if (statut.HasValue)
            query = query.Where(d => d.Statut == statut.Value);

        var resultats = await query
            .OrderByDescending(d => d.DateDemande)
            .Select(d => new DemandeAccesResponse(
                d.Id,
                d.NomEntreprise,
                d.NomContact,
                d.PrenomContact,
                d.Email,
                d.Telephone,
                d.Pays.Nom,
                d.Message,
                d.Statut.ToString(),
                d.DateDemande
            ))
            .ToListAsync();

        return Ok(resultats);
    }

    /// <summary>
    /// Traitement/Validation d'une demande par le SuperAdmin
    /// </summary>
    [HttpPost("{id:guid}/traiter")]
    [Authorize(Roles = RolesPlateforme.Equipe)]
    public async Task<IActionResult> TraiterDemande(Guid id, [FromBody] TraiterDemandeAccesRequest request)
    {
        var demande = await _db.DemandesAcces.Include(d => d.Pays).FirstOrDefaultAsync(d => d.Id == id);

        if (demande is null)
            return NotFound(new { message = "Demande introuvable." });

        if (demande.Statut != StatutDemandeAcces.EnAttente)
            return BadRequest(new { message = "Cette demande a déjà été traitée." });

        if (request.Approuver)
        {
            demande.Statut = StatutDemandeAcces.Approuvee;
            demande.DateTraitement = DateTime.UtcNow;

            // Mot de passe temporaire généré
            string motDePasseTemporaire = $"Finama@{new Random().Next(10000, 99999)}";

            // Création automatique du Tenant et du compte Administrateur
            var registerDto = new RegisterTenantRequest(
                NomEntreprise: demande.NomEntreprise,
                NomAdministrateur: demande.NomContact,
                PrenomAdministrateur: demande.PrenomContact,
                Email: demande.Email,
                MotDePasse: motDePasseTemporaire,
                PaysId: demande.PaysId
            );

            await _authService.RegisterTenantAsync(registerDto);
            await _db.SaveChangesAsync();

            // Envoi des identifiants au client par mail
            _ = Task.Run(async () =>
            {
                await _emailService.SendOtpEmailByResendAsync(
                    demande.Email,
                    $"Votre compte Finama pour {demande.NomEntreprise} a été validé ! Votre mot de passe temporaire est : {motDePasseTemporaire}"
                );
            });

            return Ok(new { message = "Demande approuvée. Le compte de l'entreprise a été créé et les identifiants envoyés." });
        }
        else
        {
            demande.Statut = StatutDemandeAcces.Rejetee;
            demande.MotifRefus = request.MotifRefus;
            demande.DateTraitement = DateTime.UtcNow;

            await _db.SaveChangesAsync();

            return Ok(new { message = "La demande d'accès a été rejetée." });
        }
    }

    /// <summary>
    /// Adresses à prévenir d'une nouvelle demande : « Notifications:EmailsAdmin » (séparées par des virgules
    /// ou des points-virgules) et les comptes SuperAdmin actifs.
    /// </summary>
    private async Task<List<string>> ObtenirEmailsAdministrateursAsync()
    {
        var configurees = (_config["Notifications:EmailsAdmin"] ?? "")
            .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var superAdmins = await _db.Utilisateurs.IgnoreQueryFilters()
            .Where(u => (u.Role == RoleUtilisateur.SuperAdmin || u.Role == RoleUtilisateur.Support) && u.EstActif && !u.IsDeleted)
            .Select(u => u.Email)
            .ToListAsync();

        return configurees.Concat(superAdmins)
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim().ToLowerInvariant())
            .Distinct()
            .ToList();
    }

    private static string H(string? valeur) => System.Net.WebUtility.HtmlEncode(valeur ?? "");

    private static (string Sujet, string Html) MailNouvelleDemande(DemandeAcces d, string pays, string urlTraitement)
    {
        var message = string.IsNullOrWhiteSpace(d.Message) ? "<i>Aucun message</i>" : H(d.Message).Replace("\n", "<br>");
        var html = $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:auto;color:#1f2937">
              <h2 style="color:#0f766e;margin-bottom:4px">Nouvelle demande d'accès</h2>
              <p style="margin-top:0;color:#6b7280">Reçue le {d.DateDemande:dd/MM/yyyy à HH:mm} (UTC)</p>
              <table style="width:100%;border-collapse:collapse;font-size:14px">
                <tr><td style="padding:6px 0;color:#6b7280;width:120px">Entreprise</td><td style="padding:6px 0"><b>{H(d.NomEntreprise)}</b></td></tr>
                <tr><td style="padding:6px 0;color:#6b7280">Contact</td><td style="padding:6px 0">{H(d.PrenomContact)} {H(d.NomContact)}</td></tr>
                <tr><td style="padding:6px 0;color:#6b7280">E-mail</td><td style="padding:6px 0"><a href="mailto:{H(d.Email)}">{H(d.Email)}</a></td></tr>
                <tr><td style="padding:6px 0;color:#6b7280">Téléphone</td><td style="padding:6px 0"><a href="tel:{H(d.Telephone)}">{H(d.Telephone)}</a></td></tr>
                <tr><td style="padding:6px 0;color:#6b7280">Pays</td><td style="padding:6px 0">{H(pays)}</td></tr>
                <tr><td style="padding:6px 0;color:#6b7280;vertical-align:top">Message</td><td style="padding:6px 0">{message}</td></tr>
              </table>
              <p style="margin:24px 0">
                <a href="{H(urlTraitement)}" style="background:#0f766e;color:#ffffff;padding:12px 20px;border-radius:8px;text-decoration:none;font-weight:600">Examiner la demande</a>
              </p>
              <p style="font-size:12px;color:#9ca3af">Vous recevez cet e-mail en tant qu'administrateur de la plateforme Finama.</p>
            </div>
            """;
        return ($"Nouvelle demande d'accès : {d.NomEntreprise}", html);
    }

    private static (string Sujet, string Html) MailAccuseReception(DemandeAcces d)
    {
        var html = $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:auto;color:#1f2937">
              <h2 style="color:#0f766e">Demande bien reçue !</h2>
              <p>Bonjour {H(d.PrenomContact)},</p>
              <p>Nous avons bien reçu votre demande d'accès à Finama pour <b>{H(d.NomEntreprise)}</b>.</p>
              <p>Notre équipe l'examine et vous recontacte très vite. Dès qu'elle sera validée, vous recevrez vos identifiants de connexion par e-mail (pensez à regarder dans vos spams).</p>
              <p>À très bientôt,<br>L'équipe Finama</p>
            </div>
            """;
        return ("Votre demande d'accès à Finama a bien été reçue", html);
    }
}