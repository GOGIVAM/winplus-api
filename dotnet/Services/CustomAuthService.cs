using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Backend.Data;
using Backend.Models;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using BC = BCrypt.Net.BCrypt;

namespace Backend.Services;

/// <summary>
/// Custom Authentication Service - replaces Cognito
/// </summary>
public interface ICustomAuthService
{
    Task<AuthResult> SignUpAsync(string email, string password, string firstName, string lastName, string? phone = null, string? role = null, string? locale = null);
    Task<AuthResult> SignInAsync(string email, string password, HttpRequest request, bool rememberMe = false);
    /// <summary>Ouvre une session pour un compte déjà authentifié par un fournisseur externe (Google).</summary>
    Task<AuthResult> SignInVerifiedUserAsync(User user, HttpRequest request);
    /// <summary>Ouvre la session après vérification du second facteur (double authentification).</summary>
    Task<AuthResult> CompleteTwoFactorSignInAsync(int userId, HttpRequest request, bool rememberMe);
    Task<AuthResult> VerifyEmailAsync(int userId, string verificationCode);
    Task<AuthResult> ResendVerificationCodeAsync(string email);
    Task<AuthResult> ForgotPasswordAsync(string email);
    Task<AuthResult> ResetPasswordAsync(string resetToken, string newPassword);
    Task<AuthResult> RefreshAccessTokenAsync(string refreshToken);
    Task<bool> LogoutAsync(string refreshToken);
    Task<bool> ChangePasswordAsync(int userId, string currentPassword, string newPassword);
    Task<AuthResult> SendPeriodicConfirmationAsync(int userId);
    Task<AuthResult> VerifyPeriodicConfirmationAsync(int userId, string code);
}

public class CustomAuthService : ICustomAuthService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IJwtService _jwtService;
    private readonly IEmailService _emailService;
    private readonly IDeviceTrackingService _deviceTrackingService;
    private readonly ILogger<CustomAuthService> _logger;
    private readonly ISessionService _sessionService;
    private readonly int _emailVerificationExpirationHours;
    private readonly int _passwordResetExpirationHours;
    private readonly TimeSpan _refreshTokenLifetime;
    /// <summary>Lot 9.7a (18.2) : « Nouvelles inscriptions » réglable dans l'admin.</summary>
    private readonly IPlatformSettings? _platformSettings;

    // Après une rotation, l'ancien refresh token reste accepté ce court laps de
    // temps : plusieurs requêtes (ou onglets) qui expirent ensemble envoient le
    // même token, et seule la première gagnait la course - les autres étaient
    // déconnectées alors que la session était bien valide.
    private static readonly TimeSpan RefreshRotationGrace = TimeSpan.FromSeconds(30);

    public CustomAuthService(
        ApplicationDbContext dbContext,
        IJwtService jwtService,
        IEmailService emailService,
        IDeviceTrackingService deviceTrackingService,
        ISessionService sessionService,
        IConfiguration configuration,
        ILogger<CustomAuthService> logger,
        IPlatformSettings? platformSettings = null)
    {
        _platformSettings = platformSettings;
        _dbContext = dbContext;
        _jwtService = jwtService;
        _emailService = emailService;
        _deviceTrackingService = deviceTrackingService;
        _sessionService = sessionService;
        _logger = logger;
        _refreshTokenLifetime = TimeSpan.FromDays(
            int.TryParse(configuration["JWT:RefreshTokenExpirationDays"], out var days) && days > 0 ? days : 30);
        _emailVerificationExpirationHours = int.TryParse(
            configuration["Auth:EmailVerificationExpirationHours"], out var hours) ? hours : 24;
        _passwordResetExpirationHours = int.TryParse(
            configuration["Auth:PasswordResetExpirationHours"], out var pwHours) ? pwHours : 1;
    }

        private static bool IsBcryptHash(string? hash)
        {
            return !string.IsNullOrWhiteSpace(hash) &&
                (hash.StartsWith("$2a$") || hash.StartsWith("$2b$") || hash.StartsWith("$2y$") || hash.StartsWith("$2x$"));
        }

        private bool TryLegacyPasswordMigration(User user, string password)
        {
            if (string.IsNullOrEmpty(user.PasswordHash))
            {
                return false;
            }

            if (!IsBcryptHash(user.PasswordHash) && password == user.PasswordHash)
            {
                _logger.LogWarning("Legacy plaintext password detected for user {Email}. Migrating to BCrypt.", user.Email);
                user.PasswordHash = BC.HashPassword(password);
                _dbContext.Update(user);
                return true;
            }

            return false;
        }

    private static readonly HashSet<string> AllowedSignUpRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "student", "teacher", "parent", "institution"
    };

    public async Task<AuthResult> SignUpAsync(
        string email,
        string password,
        string firstName,
        string lastName,
        string? phone = null,
        string? role = null,
        string? locale = null)
    {
        // Messages dans la langue du site ou de l'application (le compte n'existe pas encore).
        var en = AiLocaleHeaderHandler.Normalize(locale) == "en";
        string L(string fr, string english) => en ? english : fr;
        AuthResult Refused(string code, string field, string fr, string english) => new()
        {
            Success = false,
            ErrorCode = code,
            Message = L(fr, english),
            Errors = new() { { field, code } },
        };

        try
        {
            email = email?.Trim().ToLowerInvariant() ?? string.Empty;
            _logger.LogInformation("SignUp request for email: {Email}", email);

            if (_platformSettings != null && !_platformSettings.GetBool(PlatformSettingDefinitions.SignupEnabled))
                return Refused("signup_disabled", "signup",
                    "Les inscriptions sont momentanément fermées. Réessayez plus tard.",
                    "Sign-ups are temporarily closed. Please try again later.");

            // Validation
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
                return Refused("required", "email", "L'e-mail et le mot de passe sont obligatoires.", "Email and password are required.");

            // Même règle que l'écran d'inscription (web et mobile) : 8 caractères,
            // une majuscule, une minuscule, un chiffre, un caractère spécial.
            if (password.Length < 8 || !ValidatePasswordComplexity(password))
                return Refused("password_weak", "password",
                    "Le mot de passe doit contenir au moins 8 caractères, une majuscule, une minuscule, un chiffre et un caractère spécial.",
                    "The password needs at least 8 characters, a capital letter, a lowercase letter, a number and a special character.");

            // Check if user already exists (comptes anciens enregistrés avec des majuscules compris)
            var existingUser = _dbContext.Users.FirstOrDefault(u => u.Email.ToLower() == email);
            if (existingUser != null)
            {
                _logger.LogWarning("User already exists: {Email}", email);
                return Refused("email_taken", "email",
                    "Un compte existe déjà avec cet e-mail. Connectez-vous ou réinitialisez votre mot de passe.",
                    "An account already exists with this email. Sign in or reset your password.");
            }

            // Hash password
            var passwordHash = BC.HashPassword(password);

            // Le rôle est fourni par le client (student/teacher/parent/institution) ; on retombe
            // sur "student" si absent ou hors de la liste autorisée (ex: "admin" ne
            // peut pas être auto-attribué à l'inscription).
            var normalizedRole = !string.IsNullOrWhiteSpace(role) && AllowedSignUpRoles.Contains(role)
                ? role.ToLowerInvariant()
                : "student";

            // Create user
            var user = new User
            {
                Email = email,
                PasswordHash = passwordHash,
                FirstName = firstName ?? "",
                LastName = lastName ?? "",
                Phone = phone,
                // Lot 10.8 : pays déduit de l'indicatif (CEMAC), null si inconnu.
                Country = Backend.Utils.PhoneNumbers.CountryOf(phone),
                IsActive = true,
                IsEmailVerified = false,
                CreatedAt = DateTime.UtcNow,
                Role = normalizedRole,
                // Lot 10.6 : e-mails et WinAI dans la langue du site à l'inscription.
                Locale = AiLocaleHeaderHandler.Normalize(locale)
            };

            _dbContext.Users.Add(user);
            await _dbContext.SaveChangesAsync();

            // Generate verification code
            var verificationCode = GenerateVerificationCode();
            var emailVerificationToken = new EmailVerificationToken
            {
                UserId = user.Id,
                VerificationCode = verificationCode,
                ExpiresAt = DateTime.UtcNow.AddHours(_emailVerificationExpirationHours),
                IsVerified = false
            };

            _dbContext.EmailVerificationTokens.Add(emailVerificationToken);
            await _dbContext.SaveChangesAsync();

            // Send verification email
            await _emailService.SendEmailVerificationAsync(email, firstName ?? "", verificationCode, user.Locale);

            _logger.LogInformation("User created successfully: {Email}", email);

            return new AuthResult
            {
                Success = true,
                Message = L("Compte créé. Saisissez le code reçu par e-mail pour l'activer.",
                    "Account created. Enter the code sent by email to activate it."),
                User = new UserDto
                {
                    // Indispensable à l'attribution de la source d'arrivée (lot 10.3).
                    Id = user.Id,
                    Email = email,
                    FirstName = firstName,
                    LastName = lastName,
                    Role = normalizedRole,
                    Locale = user.Locale,
                    IsEmailVerified = false
                }
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during SignUp for email: {Email}", email);
            // Le détail de l'exception reste dans le journal, jamais dans la réponse.
            return Refused("signup_error", "signup",
                "La création du compte n'a pas abouti. Réessayez dans un instant.",
                "The account could not be created. Please try again in a moment.");
        }
    }

    /// <summary>
    /// Sign in user with email and password
    /// </summary>
    public async Task<AuthResult> SignInAsync(string email, string password, HttpRequest request, bool rememberMe = false)
    {
        try
        {
            email = email?.Trim().ToLowerInvariant() ?? string.Empty;
            _logger.LogInformation("SignIn request for email: {Email}", email);

            // Validation
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Email and password are required",
                    Errors = new() { { "signin", "Invalid credentials" } }
                };
            }

            // Get user
            var user = _dbContext.Users.FirstOrDefault(u => u.Email == email);
            if (user == null)
            {
                _logger.LogWarning("User not found: {Email}", email);
                return new AuthResult
                {
                    Success = false,
                    Message = "Invalid email or password",
                    Errors = new() { { "signin", "Invalid credentials" } }
                };
            }

            // Check if email is verified
            if (!user.IsEmailVerified)
            {
                _logger.LogWarning("Login attempt with unverified email: {Email}", email);
                return new AuthResult
                {
                    Success = false,
                    Message = "Votre adresse email n'est pas encore vérifiée. Consultez votre boîte de réception pour le code de vérification, ou utilisez « Mot de passe oublié » si vous ne le recevez pas.",
                    ErrorCode = "EMAIL_NOT_VERIFIED", // ✅ Code d'erreur spécifique
                    Errors = new() { { "email_verification", "Email not verified" } }
                };
            }

            // Verify password
            if (user.PasswordHash == null ||
                !(IsBcryptHash(user.PasswordHash)
                    ? BC.Verify(password, user.PasswordHash)
                    : TryLegacyPasswordMigration(user, password)))
            {
                _logger.LogWarning("Invalid password for user: {Email}", email);
                return new AuthResult
                {
                    Success = false,
                    Message = "Invalid email or password",
                    Errors = new() { { "signin", "Invalid credentials" } }
                };
            }

            if (!user.IsActive)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Account is inactive",
                    Errors = new() { { "account", "Account is inactive" } }
                };
            }

            if (await TwoFactorChallengeAsync(user) is { } challenge) return challenge;
            return await OpenSessionAsync(user, request, rememberMe);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during SignIn for email: {Email}", email);
            return new AuthResult
            {
                Success = false,
                Message = "An error occurred during login",
                Errors = new() { { "signin", ex.Message } }
            };
        }
    }

    /// <summary>
    /// Connexion par Google : l'identité et l'adresse ont été vérifiées par
    /// Google, il n'y a pas de mot de passe à contrôler. Même session, mêmes
    /// jetons qu'une connexion classique.
    /// </summary>
    public async Task<AuthResult> SignInVerifiedUserAsync(User user, HttpRequest request)
    {
        if (!user.IsActive)
        {
            return new AuthResult
            {
                Success = false,
                Message = "Account is inactive",
                ErrorCode = "ACCOUNT_INACTIVE",
                Errors = new() { { "account", "Account is inactive" } }
            };
        }
        // Double authentification : exigée aussi après Google.
        if (await TwoFactorChallengeAsync(user) is { } challenge) return challenge;
        // Google persiste la session, comme « Se souvenir de moi ».
        return await OpenSessionAsync(user, request, rememberMe: true);
    }

    /// <summary>
    /// Compte avec double authentification active : aucun jeton n'est émis, la réponse demande le second code
    /// (le contrôleur y joint le jeton de connexion en attente).
    /// </summary>
    private async Task<AuthResult?> TwoFactorChallengeAsync(User user)
    {
        var enabled = await _dbContext.UserTwoFactorAuthentications.AsNoTracking()
            // Seulement les secrets au format v1 (28/11/2026) : un ancien enregistrement illisible ne doit pas bloquer la connexion.
            .AnyAsync(t => t.UserId == user.Id && t.IsEnabled && t.TotpSecret != null && t.TotpSecret.StartsWith("v1:"));
        if (!enabled) return null;
        return new AuthResult
        {
            Success = true,
            RequiresTwoFactor = true,
            Message = "Saisissez le code de votre application d'authentification.",
            User = new UserDto { Id = user.Id, PublicId = user.PublicId, Email = user.Email, Role = Backend.Extensions.SuperAdmin.TokenRole(user.Role) ?? "student" },
        };
    }

    public async Task<AuthResult> CompleteTwoFactorSignInAsync(int userId, HttpRequest request, bool rememberMe)
    {
        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null || !user.IsActive || user.IsDeleted)
        {
            return new AuthResult
            {
                Success = false,
                Message = "Account is inactive",
                ErrorCode = "ACCOUNT_INACTIVE",
                Errors = new() { { "account", "Account is inactive" } },
            };
        }
        return await OpenSessionAsync(user, request, rememberMe);
    }

    /// <summary>
    /// Ouvre la session d'un compte authentifié : appareil, session, jetons
    /// d'accès et de renouvellement, dernière connexion.
    /// </summary>
    private async Task<AuthResult> OpenSessionAsync(User user, HttpRequest request, bool rememberMe)
    {
        var email = user.Email;
        try
        {
            // Track device and check if it's recognized
            var device = await _deviceTrackingService.TrackDeviceAsync(user.Id, request, rememberMe);

            // Create session
            // Passe de clôture du lot 0 : l'en-tête X-Forwarded-For (et
            // X-Real-IP) n'est plus relu ici. UseForwardedHeaders (Program.cs)
            // l'a déjà appliqué à RemoteIpAddress, uniquement si la connexion
            // vient d'un relais de confiance ; le relire brut laissait tout
            // client inscrire l'adresse de son choix dans la session.
            var ipAddress = request.HttpContext.Connection.RemoteIpAddress is { } remoteIp
                ? (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString()
                : "Unknown";
            var userAgent = request.Headers["User-Agent"].ToString();
            var deviceType = userAgent.Contains("Mobile", StringComparison.OrdinalIgnoreCase) ? "mobile"
                : userAgent.Contains("Tablet", StringComparison.OrdinalIgnoreCase) ? "tablet"
                : "desktop";
            // Le suivi de session partage ce DbContext : lancé sans await, son
            // entité restait suivie et un échec d'insertion faisait rejeter le
            // SaveChangesAsync de la connexion elle-même. On l'attend, et on
            // isole l'erreur : ne pas pouvoir tracer l'appareil ne doit jamais
            // empêcher l'utilisateur de se connecter.
            try
            {
                await _sessionService.CreateSessionAsync(
                    user.Id,
                    device?.DeviceName ?? "Navigateur",
                    deviceType,
                    ipAddress,
                    userAgent,
                    "Cameroun");
            }
            catch (Exception sessionEx)
            {
                _logger.LogWarning(sessionEx,
                    "Session non enregistrée pour {Email}  connexion poursuivie", email);
                // L'entité en échec doit être détachée, sinon le SaveChanges
                // suivant tenterait de la réinsérer.
                foreach (var entry in _dbContext.ChangeTracker.Entries<UserSession>().ToList())
                    entry.State = EntityState.Detached;
            }

            // Generate tokens
            var accessToken = _jwtService.GenerateAccessToken(user.Id, user.Email, user.Role, user.IsEmailVerified);
            var refreshToken = _jwtService.GenerateRefreshToken();

            // Save refresh token
            var refreshTokenEntity = new RefreshToken
            {
                UserId = user.Id,
                Token = refreshToken,
                ExpiresAt = DateTime.UtcNow.Add(_refreshTokenLifetime),
                CreatedAt = DateTime.UtcNow
            };

            _dbContext.RefreshTokens.Add(refreshTokenEntity);

            // Update last login
            user.LastLoginAt = DateTime.UtcNow;
            _dbContext.Update(user);

            await _dbContext.SaveChangesAsync();

            _logger.LogInformation("SignIn successful for user: {Email}", email);

            return new AuthResult
            {
                Success = true,
                Message = "Login successful",
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                ExpiresIn = 900, // 15 minutes
                User = new UserDto
                {
                    Id = user.Id,
                    PublicId = user.PublicId,
                    Email = user.Email,
                    FirstName = user.FirstName,
                    LastName = user.LastName,
                    Role = Backend.Extensions.SuperAdmin.TokenRole(user.Role),
                    AvatarUrl = user.AvatarUrl,
                    Locale = user.Locale,
                    IsEmailVerified = true,
                    VerifiedAt = user.VerifiedAt
                }
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during SignIn for email: {Email}", email);
            return new AuthResult
            {
                Success = false,
                Message = "An error occurred during login",
                Errors = new() { { "signin", ex.Message } }
            };
        }
    }

    /// <summary>
    /// Verify email with verification code
    /// </summary>
    public async Task<AuthResult> VerifyEmailAsync(int userId, string verificationCode)
    {
        try
        {
            _logger.LogInformation("Verifying email for user: {UserId}", userId);

            // Get user
            var user = _dbContext.Users.Find(userId);
            if (user == null)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "User not found",
                    Errors = new() { { "user", "User not found" } }
                };
            }

            // Audit des accès du 28/11/2026 : ce chemin ouvre une session sans mot
            // de passe ni double authentification. Il ne sert qu'à la première
            // vérification d'un compte actif.
            if (user.IsEmailVerified || user.IsDeleted || !user.IsActive)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Cette adresse est déjà vérifiée : connectez-vous avec votre mot de passe.",
                    Errors = new() { { "verification_code", "already_verified" } }
                };
            }

            // Get most recent verification token (verify_email purpose only)
            var token = _dbContext.EmailVerificationTokens
                .Where(t => t.UserId == userId && !t.IsVerified && t.Purpose == "verify_email")
                .OrderByDescending(t => t.CreatedAt)
                .FirstOrDefault();

            if (token == null)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "No verification code found",
                    Errors = new() { { "verification_code", "No verification code found" } }
                };
            }

            // Check expiration
            if (token.IsExpired)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Verification code has expired",
                    Errors = new() { { "verification_code", "Code expired" } }
                };
            }

            // Check attempts
            if (token.IsBlocked)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Too many failed attempts. Please request a new code.",
                    Errors = new() { { "verification_code", "Too many attempts" } }
                };
            }

            // Verify code
            if (token.VerificationCode != verificationCode)
            {
                token.AttemptCount++;
                _dbContext.Update(token);
                await _dbContext.SaveChangesAsync();

                return new AuthResult
                {
                    Success = false,
                    Message = "Invalid verification code",
                    Errors = new() { { "verification_code", "Invalid code" } }
                };
            }

            // Mark as verified
            user.IsEmailVerified = true;
            user.VerifiedAt = DateTime.UtcNow;
            token.IsVerified = true;
            token.VerifiedAt = DateTime.UtcNow;

            // Generate tokens so user is logged in immediately after verification
            var accessToken = _jwtService.GenerateAccessToken(user.Id, user.Email, user.Role, user.IsEmailVerified);
            var refreshToken = _jwtService.GenerateRefreshToken();

            _dbContext.RefreshTokens.Add(new RefreshToken
            {
                UserId = user.Id,
                Token = refreshToken,
                ExpiresAt = DateTime.UtcNow.Add(_refreshTokenLifetime),
                CreatedAt = DateTime.UtcNow
            });

            _dbContext.Update(user);
            _dbContext.Update(token);
            await _dbContext.SaveChangesAsync();

            _logger.LogInformation("Email verified for user: {UserId}", userId);

            return new AuthResult
            {
                Success = true,
                Message = "Email verified successfully",
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                ExpiresIn = 86400,
                User = new UserDto
                {
                    Id = user.Id,
                    PublicId = user.PublicId,
                    Email = user.Email,
                    FirstName = user.FirstName,
                    LastName = user.LastName,
                    Role = Backend.Extensions.SuperAdmin.TokenRole(user.Role),
                    AvatarUrl = user.AvatarUrl,
                    Locale = user.Locale,
                    IsEmailVerified = true
                }
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error verifying email for user: {UserId}", userId);
            return new AuthResult
            {
                Success = false,
                Message = "An error occurred during email verification",
                Errors = new() { { "verification", ex.Message } }
            };
        }
    }

    /// <summary>
    /// Resend verification code
    /// </summary>
    public async Task<AuthResult> ResendVerificationCodeAsync(string email)
    {
        try
        {
            _logger.LogInformation("Resending verification code for email: {Email}", email);

            var user = _dbContext.Users.FirstOrDefault(u => u.Email == email);
            if (user == null)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "User not found",
                    Errors = new() { { "email", "User not found" } }
                };
            }

            // Audit des accès du 28/11/2026 : sur un compte déjà vérifié, un renvoi
            // remettait le compteur d'essais à zéro pour le chemin ci-dessus.
            // Réponse identique, rien n'est envoyé.
            if (user.IsEmailVerified)
                return new AuthResult { Success = true, Message = "Verification code sent to your email" };

            // Delete old verification tokens
            var oldTokens = _dbContext.EmailVerificationTokens
                .Where(t => t.UserId == user.Id && !t.IsVerified)
                .ToList();

            _dbContext.RemoveRange(oldTokens);

            // Generate new code
            var verificationCode = GenerateVerificationCode();
            var emailVerificationToken = new EmailVerificationToken
            {
                UserId = user.Id,
                VerificationCode = verificationCode,
                ExpiresAt = DateTime.UtcNow.AddHours(_emailVerificationExpirationHours),
                IsVerified = false
            };

            _dbContext.EmailVerificationTokens.Add(emailVerificationToken);
            await _dbContext.SaveChangesAsync();

            // Send email
            await _emailService.SendEmailVerificationAsync(email, user.FirstName ?? "", verificationCode, user.Locale);

            _logger.LogInformation("Verification code resent for email: {Email}", email);

            return new AuthResult
            {
                Success = true,
                Message = "Verification code sent to your email"
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error resending verification code for email: {Email}", email);
            return new AuthResult
            {
                Success = false,
                Message = "An error occurred",
                Errors = new() { { "resend", ex.Message } }
            };
        }
    }

    /// <summary>
    /// Forgot password - send reset link
    /// </summary>
    public async Task<AuthResult> ForgotPasswordAsync(string email)
    {
        try
        {
            _logger.LogInformation("Forgot password request for email: {Email}", email);

            var user = _dbContext.Users.FirstOrDefault(u => u.Email == email);
            if (user == null)
            {
                // Don't reveal if email exists
                return new AuthResult
                {
                    Success = true,
                    Message = "If email exists, you will receive a password reset link"
                };
            }

            // Delete old reset tokens
            var oldTokens = _dbContext.PasswordResetTokens
                .Where(t => t.UserId == user.Id && !t.IsUsed)
                .ToList();

            _dbContext.RemoveRange(oldTokens);

            // Generate reset token
            var resetToken = _jwtService.GeneratePasswordResetToken();
            var passwordResetToken = new PasswordResetToken
            {
                UserId = user.Id,
                Token = resetToken,
                ExpiresAt = DateTime.UtcNow.AddHours(_passwordResetExpirationHours),
                IsUsed = false,
                CreatedAt = DateTime.UtcNow
            };

            _dbContext.PasswordResetTokens.Add(passwordResetToken);
            await _dbContext.SaveChangesAsync();

            // Send email
            var emailSent = await _emailService.SendPasswordResetAsync(email, user.FirstName ?? "", resetToken, user.Locale);

            if (emailSent)
            {
                _logger.LogInformation("Password reset email sent for user: {Email}", email);
            }
            else
            {
                _logger.LogError("Password reset email FAILED to send (Resend rejected or errored) for user: {Email}", email);
            }

            return new AuthResult
            {
                Success = true,
                Message = "If email exists, you will receive a password reset link"
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during forgot password for email: {Email}", email);
            return new AuthResult
            {
                Success = false,
                Message = "An error occurred",
                Errors = new() { { "forgot_password", ex.Message } }
            };
        }
    }

    /// <summary>
    /// Reset password with token
    /// </summary>
    public async Task<AuthResult> ResetPasswordAsync(string resetToken, string newPassword)
    {
        try
        {
            _logger.LogInformation("Reset password request");

            if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Password must be at least 8 characters",
                    Errors = new() { { "password", "Invalid password" } }
                };
            }

            // Validate token
            var (isValid, _) = _jwtService.ValidatePasswordResetToken(resetToken);
            if (!isValid)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Invalid reset token",
                    Errors = new() { { "token", "Invalid token" } }
                };
            }

            // Get reset token from DB
            var passwordResetToken = _dbContext.PasswordResetTokens
                .FirstOrDefault(t => t.Token == resetToken && !t.IsUsed);

            if (passwordResetToken == null || passwordResetToken.IsExpired)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Reset token has expired",
                    Errors = new() { { "token", "Token expired" } }
                };
            }

            var user = _dbContext.Users.Find(passwordResetToken.UserId);
            if (user == null)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "User not found",
                    Errors = new() { { "user", "User not found" } }
                };
            }

            // Hash new password
            var passwordHash = BC.HashPassword(newPassword);
            user.PasswordHash = passwordHash;

            // Cliquer sur le lien de réinitialisation reçu par email est déjà une
            // preuve de possession de la boîte mail (au moins aussi forte que le
            // code à 6 chiffres) : on évite ainsi de bloquer ensuite la connexion
            // sur IsEmailVerified pour un compte jamais vérifié qui a oublié son
            // mot de passe avant de vérifier son email.
            user.IsEmailVerified = true;

            // Mark token as used and invalidate all refresh tokens
            passwordResetToken.IsUsed = true;
            passwordResetToken.UsedAt = DateTime.UtcNow;

            // IsRevoked est une propriete calculee (=> RevokedAt != null), non
            // mappee : EF Core ne peut pas la traduire en SQL et jette une
            // InvalidOperationException, attrapee plus bas -> reponse 400 alors
            // que la reinitialisation est valide. On filtre sur la colonne.
            var refreshTokens = await _dbContext.RefreshTokens
                .Where(t => t.UserId == user.Id && t.RevokedAt == null)
                .ToListAsync();

            foreach (var token in refreshTokens)
            {
                token.RevokedAt = DateTime.UtcNow;
            }

            _dbContext.Update(user);
            _dbContext.Update(passwordResetToken);
            _dbContext.UpdateRange(refreshTokens);
            await _dbContext.SaveChangesAsync();

            // Send confirmation email
            await _emailService.SendPasswordChangedAsync(user.Email, user.FirstName ?? "", user.Locale);

            _logger.LogInformation("Password reset successful for user: {UserId}", user.Id);

            return new AuthResult
            {
                Success = true,
                Message = "Password reset successfully"
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during password reset");
            return new AuthResult
            {
                Success = false,
                Message = "An error occurred",
                Errors = new() { { "reset", ex.Message } }
            };
        }
    }

    /// <summary>
    /// Refresh access token using refresh token
    /// </summary>
    public async Task<AuthResult> RefreshAccessTokenAsync(string refreshToken)
    {
        try
        {
            _logger.LogInformation("Refreshing access token");

            if (string.IsNullOrWhiteSpace(refreshToken))
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Refresh token is required",
                    Errors = new() { { "refresh_token", "Token required" } }
                };
            }

            // Get refresh token from DB
            var refreshTokenEntity = _dbContext.RefreshTokens
                .FirstOrDefault(t => t.Token == refreshToken);

            if (refreshTokenEntity == null)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Invalid refresh token",
                    Errors = new() { { "refresh_token", "Invalid token" } }
                };
            }

            var recentlyRotated = refreshTokenEntity.IsRevoked && !refreshTokenEntity.IsExpired
                && DateTime.UtcNow - refreshTokenEntity.RevokedAt!.Value <= RefreshRotationGrace;

            if (!refreshTokenEntity.IsValid && !recentlyRotated)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "Refresh token has expired or been revoked",
                    Errors = new() { { "refresh_token", "Token expired" } }
                };
            }

            // Get user
            var user = _dbContext.Users.Find(refreshTokenEntity.UserId);
            if (user == null || !user.IsActive)
            {
                return new AuthResult
                {
                    Success = false,
                    Message = "User not found or inactive",
                    Errors = new() { { "user", "Invalid user" } }
                };
            }

            // Generate new tokens
            var newAccessToken = _jwtService.GenerateAccessToken(user.Id, user.Email, user.Role, user.IsEmailVerified);
            var newRefreshToken = _jwtService.GenerateRefreshToken();

            // Save new refresh token
            var newRefreshTokenEntity = new RefreshToken
            {
                UserId = user.Id,
                Token = newRefreshToken,
                ExpiresAt = DateTime.UtcNow.Add(_refreshTokenLifetime),
                CreatedAt = DateTime.UtcNow
            };

            // Revoke old refresh token
            refreshTokenEntity.RevokedAt ??= DateTime.UtcNow;

            _dbContext.Update(refreshTokenEntity);
            _dbContext.Add(newRefreshTokenEntity);
            await _dbContext.SaveChangesAsync();

            _logger.LogInformation("Access token refreshed for user: {UserId}", user.Id);

            return new AuthResult
            {
                Success = true,
                Message = "Token refreshed successfully",
                AccessToken = newAccessToken,
                RefreshToken = newRefreshToken,
                ExpiresIn = 900
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error refreshing access token");
            return new AuthResult
            {
                Success = false,
                Message = "An error occurred",
                Errors = new() { { "refresh", ex.Message } }
            };
        }
    }

    /// <summary>
    /// Logout - revoke refresh token
    /// </summary>
    public async Task<bool> LogoutAsync(string refreshToken)
    {
        try
        {
            _logger.LogInformation("Logout request");

            if (string.IsNullOrWhiteSpace(refreshToken))
                return true;

            var refreshTokenEntity = _dbContext.RefreshTokens
                .FirstOrDefault(t => t.Token == refreshToken);

            if (refreshTokenEntity != null && !refreshTokenEntity.IsRevoked)
            {
                refreshTokenEntity.RevokedAt = DateTime.UtcNow;
                _dbContext.Update(refreshTokenEntity);
                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("Logout successful for user: {UserId}", refreshTokenEntity.UserId);
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during logout");
            return false;
        }
    }

    /// <summary>
    /// Change password
    /// </summary>
    public async Task<bool> ChangePasswordAsync(int userId, string currentPassword, string newPassword)
    {
        try
        {
            _logger.LogInformation("Change password request for user: {UserId}", userId);

            var user = _dbContext.Users.Find(userId);
            if (user == null)
                return false;

            // Verify current password
            if (user.PasswordHash == null || !BC.Verify(currentPassword, user.PasswordHash))
                return false;

            // Validate new password
            if (newPassword.Length < 8 || !ValidatePasswordComplexity(newPassword))
                return false;

            // Hash and save new password
            user.PasswordHash = BC.HashPassword(newPassword);
            _dbContext.Update(user);

            // Revoke all refresh tokens
            // Meme correction que dans ResetPasswordAsync : IsRevoked n'est pas
            // une colonne, on filtre sur RevokedAt.
            var refreshTokens = await _dbContext.RefreshTokens
                .Where(t => t.UserId == userId && t.RevokedAt == null)
                .ToListAsync();

            foreach (var token in refreshTokens)
            {
                token.RevokedAt = DateTime.UtcNow;
            }

            _dbContext.UpdateRange(refreshTokens);
            await _dbContext.SaveChangesAsync();

            // Send confirmation email
            await _emailService.SendPasswordChangedAsync(user.Email, user.FirstName ?? "", user.Locale);

            _logger.LogInformation("Password changed for user: {UserId}", userId);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error changing password for user: {UserId}", userId);
            return false;
        }
    }

    // ============ Reconfirmation périodique mobile (style WhatsApp) ============

    /// <summary>
    /// Génère un code à 6 chiffres, l'enregistre en base et l'envoie par email.
    /// Fréquence recommandée : tous les 30-45 jours (vérification côté mobile).
    /// </summary>
    public async Task<AuthResult> SendPeriodicConfirmationAsync(int userId)
    {
        try
        {
            var user = await _dbContext.Users.FindAsync(userId);
            if (user == null || !user.IsActive)
                return new AuthResult { Success = false, Message = "Utilisateur introuvable", ErrorCode = "USER_NOT_FOUND" };

            // Invalider tout code periodic_confirm non expiré existant pour cet utilisateur
            var existing = _dbContext.EmailVerificationTokens
                .Where(t => t.UserId == userId && t.Purpose == "periodic_confirm" && !t.IsVerified)
                .ToList();
            _dbContext.EmailVerificationTokens.RemoveRange(existing);

            var code = GenerateVerificationCode();
            var token = new EmailVerificationToken
            {
                UserId = userId,
                VerificationCode = code,
                ExpiresAt = DateTime.UtcNow.AddMinutes(10),
                IsVerified = false,
                Purpose = "periodic_confirm"
            };

            _dbContext.EmailVerificationTokens.Add(token);
            await _dbContext.SaveChangesAsync();

            await _emailService.SendPeriodicConfirmationAsync(user.Email, user.FirstName ?? "", code, user.Locale);

            _logger.LogInformation("[PeriodicConfirm] Code envoyé  userId={UserId} email={Email}", userId, user.Email);

            return new AuthResult { Success = true, Message = "Code de confirmation envoyé par email." };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PeriodicConfirm] Erreur lors de l'envoi du code  userId={UserId}", userId);
            return new AuthResult { Success = false, Message = "Erreur lors de l'envoi du code.", Errors = new() { { "send", ex.Message } } };
        }
    }

    /// <summary>
    /// Valide le code de reconfirmation périodique, met à jour LastPeriodicConfirmAt
    /// et réémet un JWT + RefreshToken frais.
    /// </summary>
    public async Task<AuthResult> VerifyPeriodicConfirmationAsync(int userId, string code)
    {
        try
        {
            var token = await _dbContext.EmailVerificationTokens
                .Where(t => t.UserId == userId && t.Purpose == "periodic_confirm" && !t.IsVerified)
                .OrderByDescending(t => t.CreatedAt)
                .FirstOrDefaultAsync();

            if (token == null)
                return new AuthResult { Success = false, Message = "Aucun code en attente.", ErrorCode = "NO_PENDING_CODE" };

            token.AttemptCount++;

            if (token.IsBlocked)
            {
                _dbContext.EmailVerificationTokens.Update(token);
                await _dbContext.SaveChangesAsync();
                return new AuthResult { Success = false, Message = "Trop de tentatives. Demande un nouveau code.", ErrorCode = "TOO_MANY_ATTEMPTS" };
            }

            if (token.IsExpired)
            {
                _dbContext.EmailVerificationTokens.Update(token);
                await _dbContext.SaveChangesAsync();
                return new AuthResult { Success = false, Message = "Code expiré. Demande un nouveau code.", ErrorCode = "CODE_EXPIRED" };
            }

            if (token.VerificationCode != code)
            {
                _dbContext.EmailVerificationTokens.Update(token);
                await _dbContext.SaveChangesAsync();
                return new AuthResult { Success = false, Message = "Code incorrect.", ErrorCode = "INVALID_CODE" };
            }

            // Code valide  marquer et mettre à jour la date de reconfirmation
            token.IsVerified = true;
            token.VerifiedAt = DateTime.UtcNow;

            var user = await _dbContext.Users.FindAsync(userId)
                ?? throw new InvalidOperationException("User not found");

            user.LastPeriodicConfirmAt = DateTime.UtcNow;
            user.UpdatedAt = DateTime.UtcNow;

            // Émettre un nouveau couple de tokens
            var accessToken = _jwtService.GenerateAccessToken(user.Id, user.Email, user.Role, user.IsEmailVerified);
            var refreshToken = _jwtService.GenerateRefreshToken();

            _dbContext.RefreshTokens.Add(new RefreshToken
            {
                UserId = user.Id,
                Token = refreshToken,
                ExpiresAt = DateTime.UtcNow.Add(_refreshTokenLifetime),
                CreatedAt = DateTime.UtcNow
            });

            _dbContext.EmailVerificationTokens.Update(token);
            _dbContext.Users.Update(user);
            await _dbContext.SaveChangesAsync();

            _logger.LogInformation("[PeriodicConfirm] Reconfirmation validée  userId={UserId}", userId);

            return new AuthResult
            {
                Success = true,
                Message = "Identité confirmée avec succès.",
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                ExpiresIn = 86400,
                User = new UserDto { Id = user.Id, PublicId = user.PublicId, Email = user.Email, Role = Backend.Extensions.SuperAdmin.TokenRole(user.Role), AvatarUrl = user.AvatarUrl,
                    Locale = user.Locale, IsEmailVerified = user.IsEmailVerified }
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PeriodicConfirm] Erreur lors de la vérification  userId={UserId}", userId);
            return new AuthResult { Success = false, Message = "Erreur lors de la vérification.", Errors = new() { { "verify", ex.Message } } };
        }
    }

    // ============ Private Helper Methods ============

    private string GenerateVerificationCode()
    {
        // Audit des accès du 28/11/2026 : générateur cryptographique (Random n'est pas imprévisible).
        return System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
    }

    private bool ValidatePasswordComplexity(string password)
    {
        if (string.IsNullOrWhiteSpace(password))
            return false;

        bool hasUpper = password.Any(char.IsUpper);
        bool hasLower = password.Any(char.IsLower);
        bool hasDigit = password.Any(char.IsDigit);
        bool hasSpecial = password.Any(ch => !char.IsLetterOrDigit(ch));

        return hasUpper && hasLower && hasDigit && hasSpecial;
    }
}
