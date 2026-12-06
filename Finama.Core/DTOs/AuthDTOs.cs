namespace Finama.Core.DTOs;

public record LoginRequest(
    string Email,
    string MotDePasse
);

public record RegisterTenantRequest(
    string NomEntreprise,
    string Email,
    string MotDePasse,
    string NomAdministrateur,
    string PrenomAdministrateur,
    Guid PaysId                        // ID depuis GET /api/pays
);

public record AuthResponse(
    string AccessToken,
    string RefreshToken,
    DateTime ExpireAt,
    string NomUtilisateur,
    string Email,
    string Role,
    Guid TenantId,
    string NomEntreprise,
    string Pays,
    string Devise,
    string DeviseSymbole,
    decimal TauxTVA,
    bool RequiresOtp,
    string? Message,
    bool DoitChangerMotDePasse
);

public record RefreshTokenRequest(
    string AccessToken,
    string RefreshToken
);

public record VerifyOtpRequest(string Email, string CodeOtp);

/// <summary>Mot de passe oublié, étape 1 : envoi d'un code de réinitialisation par e-mail.</summary>
public record MotDePasseOublieRequest(string Email);

/// <summary>Mot de passe oublié, étape 2 : code reçu + nouveau mot de passe.</summary>
public record ReinitialiserMotDePasseRequest(string Email, string Code, string NouveauMotDePasse);

public class ChangerMotDePasseRequest
{
    public string AncienMotDePasseOuCode { get; set; } = string.Empty;
    public string NouveauMotDePasse { get; set; } = string.Empty;
}

public class AuthResult
{
    public bool IsSuccess { get; set; }
    public string Message { get; set; } = string.Empty;

    /// <summary>Nouvelle session émise après un changement de mot de passe (claim pwd_change retiré).</summary>
    public AuthResponse? Session { get; set; }

    public static AuthResult Success(string message = "Opération réussie.")
        => new() { IsSuccess = true, Message = message };

    public static AuthResult Failure(string message)
        => new() { IsSuccess = false, Message = message };
}