using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>
/// Rappels d'échéance envoyés par e-mail aux administrateurs des entreprises clientes :
///  • J-7  : l'abonnement (ou l'essai) se termine dans 7 jours ou moins ;
///  • J-1  : il se termine dans moins de 24 h ;
///  • J0   : il vient d'expirer (depuis moins de 3 jours) : l'accès est bloqué.
/// Chaque rappel part une seule fois par échéance (clé dans NotificationsEnvoyees, TenantId null).
/// Envoi de 8 h à 20 h (heure de Lomé = UTC). Désactivé par défaut en développement :
/// « Abonnement:RappelsActifs » = true pour l'activer, false pour le couper en production.
/// </summary>
public class RappelsAbonnementService : BackgroundService
{
    private static readonly TimeSpan Intervalle = TimeSpan.FromMinutes(30);

    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _config;
    private readonly IHostEnvironment _env;
    private readonly ILogger<RappelsAbonnementService> _log;

    public RappelsAbonnementService(IServiceScopeFactory scopes, IConfiguration config, IHostEnvironment env,
        ILogger<RappelsAbonnementService> log)
    {
        _scopes = scopes;
        _config = config;
        _env = env;
        _log = log;
    }

    private bool EstActif => _config.GetValue<bool?>("Abonnement:RappelsActifs") ?? !_env.IsDevelopment();

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!EstActif)
        {
            _log.LogInformation("Rappels d'abonnement désactivés (Abonnement:RappelsActifs).");
            return;
        }

        await Task.Delay(TimeSpan.FromMinutes(2), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await ExecuterTourAsync(stop); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Rappels d'abonnement : tour interrompu"); }
            await Task.Delay(Intervalle, stop);
        }
    }

    private async Task ExecuterTourAsync(CancellationToken ct)
    {
        var maintenant = DateTime.UtcNow;
        if (maintenant.Hour is < 8 or >= 20) return;

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var email = scope.ServiceProvider.GetRequiredService<IEmailService>();

        var echeances = await db.Tenants.IgnoreQueryFilters()
            .Where(t => !t.IsDeleted && t.EstActif && t.AbonnementExpireAt != null
                        && t.AbonnementExpireAt >= maintenant.AddDays(-3) && t.AbonnementExpireAt <= maintenant.AddDays(7))
            .Select(t => new { t.Id, t.Nom, t.Email, t.Plan, Expire = t.AbonnementExpireAt!.Value })
            .ToListAsync(ct);

        foreach (var t in echeances)
        {
            var etape = t.Expire <= maintenant ? "J0" : t.Expire <= maintenant.AddDays(1) ? "J1" : "J7";
            var cle = $"rappel-abo:{t.Id}:{etape}:{t.Expire:yyyyMMdd}";
            if (await db.NotificationsEnvoyees.IgnoreQueryFilters().AnyAsync(n => n.TenantId == null && n.Cle == cle, ct))
                continue;

            var destinataires = await db.Utilisateurs.IgnoreQueryFilters()
                .Where(u => u.TenantId == t.Id && !u.IsDeleted && u.EstActif && u.Role == RoleUtilisateur.AdminTenant)
                .Select(u => new { u.Email, u.Prenom })
                .ToListAsync(ct);
            if (destinataires.Count == 0 && !string.IsNullOrWhiteSpace(t.Email))
                destinataires.Add(new { t.Email, Prenom = "" });

            var envoye = false;
            foreach (var d in destinataires.DistinctBy(x => x.Email.ToLowerInvariant()))
            {
                var (sujet, html) = Mail(etape, d.Prenom, t.Nom, t.Plan == PlanAbonnement.Trial, t.Expire);
                try { await email.SendEmailAsync(d.Email, sujet, html); envoye = true; }
                catch (Exception ex) { _log.LogError(ex, "Rappel {Etape} de {Entreprise} : échec d'envoi à {Email}", etape, t.Nom, d.Email); }
            }

            // Marqué même sans destinataire, pour ne pas retenter toutes les 30 minutes ; en cas d'échec d'envoi, on retente.
            if (envoye || destinataires.Count == 0)
            {
                db.NotificationsEnvoyees.Add(new NotificationEnvoyee { TenantId = null, Cle = cle });
                await db.SaveChangesAsync(ct);
            }
        }
    }

    private (string Sujet, string Html) Mail(string etape, string prenom, string entreprise, bool essai, DateTime expire)
    {
        static string H(string? v) => System.Net.WebUtility.HtmlEncode(v ?? "");
        var quoi = essai ? "votre essai gratuit" : "votre abonnement";
        var date = expire.ToString("dd/MM/yyyy");

        var (sujet, titre, texte) = etape switch
        {
            "J7" => ($"{entreprise} : {quoi} Finama se termine le {date}",
                     $"{Majuscule(quoi)} se termine bientôt",
                     $"{Majuscule(quoi)} Finama pour <b>{H(entreprise)}</b> se termine le <b>{date}</b>. " +
                     "Pensez à le renouveler pour continuer à vendre et suivre votre stock sans interruption."),
            "J1" => ($"Dernier jour : {quoi} Finama se termine demain",
                     $"{Majuscule(quoi)} se termine demain",
                     $"{Majuscule(quoi)} Finama pour <b>{H(entreprise)}</b> se termine le <b>{date}</b>. " +
                     "Sans renouvellement, l'accès à Finama sera suspendu. Vos données restent conservées."),
            _ => ($"{entreprise} : {quoi} Finama a expiré",
                  $"{Majuscule(quoi)} a expiré",
                  $"{Majuscule(quoi)} Finama pour <b>{H(entreprise)}</b> a pris fin le <b>{date}</b> : l'accès est suspendu. " +
                  "Rassurez-vous, <b>toutes vos données sont conservées</b>. Renouvelez pour retrouver votre compte tel que vous l'avez laissé."),
        };

        var html = $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:auto;color:#1f2937">
              <h2 style="color:{(etape == "J0" ? "#b91c1c" : "#0f766e")}">{titre}</h2>
              <p>Bonjour {H(prenom)},</p>
              <p>{texte}</p>
              {BlocRenouvellement()}
              <p>Merci pour votre confiance,<br>L'équipe Finama</p>
            </div>
            """;
        return (sujet, html);
    }

    /// <summary>Comment renouveler : « Support:WhatsApp » (numéro international) et/ou « Abonnement:InstructionsPaiement ».</summary>
    private string BlocRenouvellement()
    {
        static string H(string? v) => System.Net.WebUtility.HtmlEncode(v ?? "");
        var instructions = _config["Abonnement:InstructionsPaiement"];
        var whatsapp = _config["Support:WhatsApp"];
        var chiffres = new string((whatsapp ?? "").Where(char.IsDigit).ToArray());

        var bloc = "<div style=\"background:#f0fdfa;border-radius:8px;padding:14px 16px;margin:18px 0\"><b>Pour renouveler</b><br>";
        bloc += string.IsNullOrWhiteSpace(instructions)
            ? "Contactez l'équipe Finama : nous vous indiquerons les modalités de paiement (Mobile Money, espèces ou virement)."
            : H(instructions);
        bloc += "</div>";

        if (chiffres.Length >= 8)
            bloc += $"""<p><a href="https://wa.me/{chiffres}" style="background:#25d366;color:#ffffff;padding:12px 20px;border-radius:8px;text-decoration:none;font-weight:600">Nous écrire sur WhatsApp ({H(whatsapp)})</a></p>""";
        return bloc;
    }

    private static string Majuscule(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];
}
