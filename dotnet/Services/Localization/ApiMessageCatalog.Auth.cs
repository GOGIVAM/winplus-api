namespace Backend.Services.Localization;

public static partial class ApiMessageCatalog
{
    /// <summary>Messages communs à tous les domaines.</summary>
    private static void RegisterCommon()
    {
        // Groupes de discussion (T4, 30/11/2026) : sur develop, cette entrée est dans ApiMessageCatalog.Courses.cs
        // (catalogue étendu, pas encore livré) ; placée ici dans la branche de livraison des correctifs.
        Add("group.members_related_only", "Tu ne peux ajouter que des personnes avec qui tu es déjà en relation (lien, classe, groupe ou conversation).",
            "You can only add people you are already connected with (link, class, group or conversation).");
        Add("common.server_error", "Une erreur est survenue sur le serveur. Réessayez dans un instant.", "Something went wrong on the server. Try again in a moment.",
            "Internal server error", "Server error", "Erreur serveur");
        Add("common.error", "Une erreur est survenue. Réessayez dans un instant.", "Something went wrong. Try again in a moment.",
            "An error occurred", "Une erreur est survenue");
        Add("common.access_denied", "Accès refusé.", "Access denied.", "Forbidden");
        Add("common.not_authenticated", "Votre session a expiré. Reconnectez-vous.", "Your session has expired. Please log in again.",
            "User not authenticated", "Unauthorized");
        Add("common.body_required", "La requête est incomplète.", "The request is incomplete.", "Request body is required", "Corps de requête manquant");
        Add("common.user_not_found", "Utilisateur introuvable.", "User not found.");
        Add("common.account_not_found", "Compte introuvable.", "Account not found.");
        AddPattern("common.user_id_not_found", "Utilisateur {0} introuvable.", "User {0} not found.");
    }

    /// <summary>Connexion, inscription, mot de passe, vérification d'e-mail, double authentification.</summary>
    private static void RegisterAuth()
    {
        Add("auth.invalid_credentials", "E-mail ou mot de passe incorrect.", "Incorrect email or password.", "Invalid email or password", "Invalid credentials");
        Add("auth.account_inactive", "Ce compte est désactivé.", "This account is inactive.", "Account is inactive");
        Add("auth.user_not_found_or_inactive", "Compte introuvable ou désactivé.", "Account not found or inactive.", "User not found or inactive");
        Add("auth.email_not_verified",
            "Votre adresse email n'est pas encore vérifiée. Consultez votre boîte de réception pour le code de vérification, ou utilisez « Mot de passe oublié » si vous ne le recevez pas.",
            "Your email address is not verified yet. Check your inbox for the verification code, or use “Forgot password” if you do not receive it.");
        Add("auth.email_already_verified", "Cette adresse est déjà vérifiée : connectez-vous avec votre mot de passe.", "This address is already verified: log in with your password.");
        Add("auth.login_error", "La connexion n'a pas abouti. Réessayez dans un instant.", "Login failed. Try again in a moment.", "An error occurred during login");
        Add("auth.login_success", "Connexion réussie.", "Login successful.");
        Add("auth.logout_success", "Déconnexion effectuée.", "Logged out successfully.");
        Add("auth.signup_failed", "La création du compte n'a pas abouti. Réessayez dans un instant.", "The account could not be created. Try again in a moment.");
        Add("auth.email_required", "L'adresse e-mail est obligatoire.", "The email address is required.", "Email is required");
        Add("auth.email_password_required", "L'e-mail et le mot de passe sont obligatoires.", "Email and password are required.");
        Add("auth.email_code_required", "L'e-mail et le code de vérification sont obligatoires.", "Email and verification code are required.");
        Add("auth.passwords_required", "L'ancien et le nouveau mot de passe sont obligatoires.", "Current and new password are required.");
        Add("auth.password_too_short", "Le mot de passe doit contenir au moins 8 caractères.", "The password must be at least 8 characters long.", "Password must be at least 8 characters");
        Add("auth.passwords_mismatch", "Les deux mots de passe ne correspondent pas.", "The two passwords do not match.");
        Add("auth.password_change_failed", "Le mot de passe n'a pas été modifié : vérifiez le mot de passe actuel.", "The password was not changed: check your current password.",
            "Failed to change password. Invalid current password?");
        Add("auth.password_changed", "Mot de passe modifié.", "Password changed successfully.");
        Add("auth.password_reset_done", "Mot de passe réinitialisé.", "Password reset successfully.");
        Add("auth.reset_link_sent", "Si cette adresse existe, vous recevrez un lien de réinitialisation.", "If the email exists, you will receive a password reset link.",
            "If email exists, you will receive a password reset link");
        Add("auth.reset_token_invalid", "Ce lien n'est plus valide. Demandez-en un nouveau.", "This link is no longer valid. Request a new one.", "Invalid reset token", "Reset token has expired");
        Add("auth.link_incomplete", "Le lien est incomplet.", "The link is incomplete.");
        Add("auth.link_password_required", "Le lien et le nouveau mot de passe sont requis.", "The link and the new password are required.");
        Add("auth.token_invalid", "Votre session a expiré. Reconnectez-vous.", "Your session has expired. Please log in again.",
            "Invalid token", "Token invalide", "Invalid user ID in token", "Invalid refresh token", "Refresh token has expired or been revoked", "Refresh token is required");
        Add("auth.token_refreshed", "Session prolongée.", "Token refreshed successfully.");
        Add("auth.code_required", "Le code est requis.", "The code is required.");
        Add("auth.code_incorrect", "Code incorrect.", "Incorrect code.", "Invalid verification code");
        Add("auth.code_expired", "Code expiré. Demandez un nouveau code.", "This code has expired. Request a new one.", "Verification code has expired");
        AddVariant("auth.code_expired", "Code expiré. Demande un nouveau code.", "This code has expired. Request a new one.");
        Add("auth.code_missing", "Aucun code en attente.", "No code is pending.", "No verification code found");
        Add("auth.code_too_many_attempts", "Trop de tentatives. Demandez un nouveau code.", "Too many attempts. Request a new code.",
            "Too many failed attempts. Please request a new code.");
        AddVariant("auth.code_too_many_attempts", "Trop de tentatives. Demande un nouveau code.", "Too many attempts. Request a new code.");
        Add("auth.code_sent", "Code de confirmation envoyé par e-mail.", "Confirmation code sent by email.", "Code de confirmation envoyé par email.", "Verification code sent to your email");
        Add("auth.code_send_failed", "Le code n'a pas pu être envoyé. Réessayez dans un instant.", "The code could not be sent. Try again in a moment.", "Erreur lors de l'envoi du code.");
        Add("auth.verification_error", "La vérification n'a pas abouti. Réessayez dans un instant.", "Verification failed. Try again in a moment.",
            "Erreur lors de la vérification.", "An error occurred during verification", "An error occurred during email verification");
        Add("auth.email_verified", "Adresse e-mail vérifiée.", "Email verified successfully.");
        Add("auth.identity_confirmed", "Identité confirmée.", "Identity confirmed.", "Identité confirmée avec succès.");
        Add("auth.verification_expired", "La vérification a expiré : reconnectez-vous.", "The verification has expired: log in again.");
        Add("auth.too_many_tries", "Trop d'essais : reconnectez-vous.", "Too many attempts: log in again.");
        Add("auth.google_failed", "La connexion avec Google n'a pas abouti.", "Signing in with Google did not complete.");
        Add("auth.google_unavailable", "La connexion avec Google n'est pas disponible.", "Signing in with Google is not available.");
        Add("auth.2fa_unavailable", "Double authentification indisponible.", "Two-factor authentication is unavailable.");
        Add("auth.2fa_code_prompt", "Saisissez le code à 6 chiffres de votre application d'authentification, ou un code de secours.",
            "Enter the 6-digit code from your authenticator app, or a backup code.");
        Add("auth.2fa_app_code_prompt", "Saisissez le code de votre application d'authentification.", "Enter the code from your authenticator app.");
        Add("auth.2fa_scan_prompt", "Scannez le QR code avec votre application d'authentification, puis saisissez le code à 6 chiffres affiché.",
            "Scan the QR code with your authenticator app, then enter the 6-digit code it shows.");
    }
}
