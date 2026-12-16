using Finama.Core.Entities;

namespace Finama.Core.DTOs;

public class ChangerStatutTenantRequest
{
    public bool EstActif { get; set; }
}

public record DemandeAccesResponseDto(
    Guid Id,
    string NomEntreprise,
    string NomContact,
    string PrenomContact,
    string Email,
    string Telephone,
    Guid PaysId,
    string Message,
    int Statut, // 0 = EnAttente, 1 = Approuve, 2 = Rejete
    DateTime DateDemande,
    DateTime? DateTraitement = null,
    string? MotifRefus = null
);

public record ValiderDemandeAccesRequest(
    Guid DemandeId,
    bool Approuver
);

public record TenantAdminDto(
    Guid Id, string Nom, string Email, string Pays,
    string Plan, DateTime? AbonnementExpireAt, bool EstActif, int NbUtilisateurs,
    Guid? GroupeCle = null, int NbStructures = 1, List<string>? AutresStructures = null,
    DateTime? EssaiProJusquau = null, int JoursGrace = AbonnementConstants.JoursGraceDefaut);

public record UtilisateurAdminDto(
    Guid Id, Guid? TenantId, string Nom, string Prenom, string Email,
    string Role, bool EstActif, DateTime? DerniereConnexionAt);

/// <summary>Entreprise inscrite dont aucun utilisateur ne s'est jamais connecté : à relancer.</summary>
public record ProspectARelancerDto(
    Guid TenantId, string Entreprise, string Contact, string Email, string? Telephone,
    DateTime DateInscription, DateTime? AbonnementExpireAt, int NbRelances, DateTime? DerniereRelance);

/// <summary>
/// Activité d'une entreprise cliente. Statut : « Actif » (activité ≤ 7 j), « ASurveiller » (8 à 14 j),
/// « Inactif » (&gt; 14 j), « JamaisConnecte ».
/// </summary>
public record ActiviteClientDto(
    Guid TenantId, string Entreprise, string Contact, string Email, string? Telephone,
    string Plan, DateTime? AbonnementExpireAt, DateTime DateInscription,
    DateTime? DerniereConnexion, DateTime? DerniereActivite, int? JoursSansActivite,
    int Ventes30j, decimal ChiffreAffaires30j, int Ecritures30j,
    string Statut, int NbRelances, DateTime? DerniereRelance);

/// <summary>
/// Activation / prolongation d'un abonnement. Si Montant &gt; 0, le paiement est enregistré
/// et un reçu est envoyé par e-mail à l'entreprise.
/// </summary>
public record ActiverAbonnementRequest(
    PlanAbonnement Plan, int DureeJours,
    decimal? Montant = null, ModePaiementAbonnement? Mode = null, string? Reference = null, string? Note = null,
    bool AppliquerAuGroupe = false);

/// <summary>Correction directe de la formule et de la date de fin (aucun paiement enregistré).</summary>
public record ModifierEcheanceRequest(PlanAbonnement Plan, DateTime DateFin, bool AppliquerAuGroupe = false);

/// <summary>Essai des fonctions payantes (date de fin, null = verrouillées) et délai de grâce après l'échéance.</summary>
public record ModifierAccesAbonnementRequest(DateTime? EssaiProJusquau, int JoursGrace, bool AppliquerAuGroupe = false);

public record PaiementAbonnementDto(
    Guid Id, Guid TenantId, string Entreprise, decimal Montant, string Devise, string Mode,
    string? Reference, string? Note, string Plan, int DureeJours, DateTime DatePaiement,
    DateTime PeriodeDebut, DateTime PeriodeFin, string? EnregistrePar);

public record MontantMensuelDto(int Annee, int Mois, decimal Montant, int NbPaiements);

public record ResumePaiementsDto(
    decimal CeMois, int NbPaiementsCeMois, decimal MoisPrecedent, decimal DouzeDerniersMois,
    int ClientsPayants, int EssaisEnCours, int ExpirentSous30Jours, int Expires,
    List<MontantMensuelDto> ParMois);

// ===== Tableau de bord SaaS (SuperAdmin) =====

public record InscriptionsSemaineDto(DateTime DebutSemaine, int Demandes, int Entreprises);

public record EcheanceDto(Guid TenantId, string Entreprise, string Plan, DateTime AbonnementExpireAt, string Email, string? Telephone);

public record TableauDeBordSaasDto(
    int DemandesEnAttente,
    int Entreprises, int EnEssai, int Payants, int Expires, int Suspendues,
    int EssaisTermines, int EssaisConvertis,
    decimal EncaisseMois, decimal EncaisseMoisPrecedent, decimal RevenuMensuelEstime,
    int Actifs7Jours, int ASurveiller, int Inactifs, int JamaisConnectes,
    List<InscriptionsSemaineDto> InscriptionsParSemaine,
    List<EcheanceDto> Echeances30Jours);

// ===== Journal des actions, suppression d'entreprise, refus motivé, message aux clients =====

public record JournalAdminDto(Guid Id, DateTime DateAction, string? Par, string Action, Guid? TenantId, string? Cible, string? Details);

/// <summary>Suppression d'une entreprise : le nom doit être retapé pour confirmer.</summary>
public record SupprimerTenantRequest(string ConfirmationNom);

public record RefuserDemandeRequest(string? Motif, bool EnvoyerEmail = true);

/// <summary>Cible : « tous », « essai », « payants » ou « expires ».</summary>
public record MessageClientsRequest(string Sujet, string Message, string Cible = "tous", bool TestSeulement = false);

public record DestinatairesMessageDto(int Entreprises, int Destinataires);

public record ResultatMessageDto(int Envoyes, int Echecs, List<string> EchecsEmails);
