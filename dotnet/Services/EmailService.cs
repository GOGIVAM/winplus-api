using System.Net.Http.Headers;
using System.Text;

namespace Backend.Services;

public interface IEmailService
{
    Task<bool> SendEmailVerificationAsync(string email, string firstName, string verificationCode, string locale = "fr");
    Task<bool> SendPasswordResetAsync(string email, string firstName, string resetToken, string locale = "fr");
    Task<bool> SendPasswordChangedAsync(string email, string firstName, string locale = "fr");
    Task<bool> SendNewDeviceLoginAsync(string email, string firstName, string deviceName, string ipAddress, string locale = "fr");
    Task<bool> SendTwoFactorCodeAsync(string email, string firstName, string code, string locale = "fr");
    Task<bool> SendEmailChangeVerificationAsync(string email, string firstName, string verificationCode, string locale = "fr");
    Task<bool> SendPaymentConfirmationAsync(string email, string firstName, decimal amount, string reference, DateTime completedAt, IEnumerable<(string Title, int SubjectId)>? items = null, string locale = "fr");
    Task<bool> SendSubscriptionExpiryReminderAsync(string email, string firstName, DateTime expiryDate, string locale = "fr");
    Task<bool> SendPeriodicConfirmationAsync(string email, string firstName, string code, string locale = "fr");
    /// <summary>
    /// Envoi d'un e-mail libre. La catégorie est obligatoire : elle décide si les
    /// préférences de notification du destinataire s'appliquent (tout sauf
    /// <see cref="NotificationCategory.Transactional"/>). La vérification est faite ici,
    /// une fois pour tous les émetteurs (Partie 12.3). Renvoie false si l'envoi est
    /// refusé par les préférences ou par le fournisseur.
    /// </summary>
    Task<bool> SendGenericEmailAsync(string to, string subject, string htmlContent, NotificationCategory category);

    /// <summary>
    /// Même envoi, avec une adresse de réponse (en-tête Reply-To) : « Répondre » dans la messagerie écrit
    /// directement à cette adresse (ex. l'auteur d'un message de contact) au lieu de l'expéditeur WinPlus.
    /// Par défaut (implémentations de test), l'adresse de réponse est ignorée.
    /// </summary>
    Task<bool> SendGenericEmailAsync(string to, string subject, string htmlContent, NotificationCategory category, string? replyTo)
        => SendGenericEmailAsync(to, subject, htmlContent, category);
}

public class EmailService : IEmailService
{
    private readonly EmailDelivery _delivery;
    private readonly string _fromEmail;
    private readonly string _fromName;
    private readonly string _logoUrl;
    private readonly string _frontendUrl;
    private readonly ILogger<EmailService> _logger;
    private readonly INotificationPreferenceService _preferences;
    private readonly IEmailSuppressionService? _suppressions;
    private readonly IEmailUnsubscribeService? _unsubscribe;

    public EmailService(IHttpClientFactory httpClientFactory, IConfiguration configuration, ILogger<EmailService> logger, INotificationPreferenceService preferences, SesEmailSender? ses = null,
        IEmailSuppressionService? suppressions = null, IEmailUnsubscribeService? unsubscribe = null)
    {
        _logger = logger;
        _preferences = preferences;
        _suppressions = suppressions;
        _unsubscribe = unsubscribe;
        _fromEmail = configuration["Resend:FromEmail"] ?? "support@winplus.cm";
        _fromName  = configuration["Resend:FromName"]  ?? "WinPlus";
        // Le logo est servi par une URL publique, jamais en base64 : Gmail,
        // Outlook web et Yahoo bloquent les images en data: URI, ce qui laissait
        // un cadre vide en tête de chaque email.
        _logoUrl   = configuration["Email:LogoUrl"]    ?? "https://winplus.cm/email/logo-winplus.png";
        _frontendUrl = (configuration["App:FrontendUrl"] ?? "https://winplus.cm").TrimEnd('/');

        _routing = EmailRouting.From(configuration);
        // Intégration : une clé Resend distincte (ou aucune, si rien ne doit partir).
        var apiKey = configuration["Resend:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey) && !_routing.IsIntegration && ses == null)
            throw new InvalidOperationException("Resend:ApiKey non configuré");

        // Resend est sauté s'il est coupé (clé vide ou « desactive ») et que SES peut
        // envoyer. Sans SES, Resend est toujours appelé.
        HttpClient? resend = null;
        if (ses == null || !IsResendDisabled(apiKey))
        {
            resend = httpClientFactory.CreateClient("ResendClient");
            if (!string.IsNullOrWhiteSpace(apiKey))
                resend.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        _delivery = new EmailDelivery(resend, ses, logger);
    }

    private static bool IsResendDisabled(string? apiKey) =>
        string.IsNullOrWhiteSpace(apiKey) || apiKey.Trim().Equals("desactive", StringComparison.OrdinalIgnoreCase);

    private readonly EmailRouting _routing;

    // ─────────────────────────────────────────────────────────────────────────
    //  EMAIL : Vérification du compte (code à 6 chiffres)
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<bool> SendEmailVerificationAsync(string email, string firstName, string verificationCode, string locale = "fr")
    {
        var isEn = IsEn(locale);
        var body = isEn ? $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 8px 32px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            Hi <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, here is your 6-digit code to activate your WinPlus account. Enter it in the app to continue.
          </p>
        </td></tr>
      </table>

      {OtpBlock(verificationCode)}

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 32px;"">
          <span style=""font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;"">
            This code expires in <span style=""font-family:'SFMono-Regular',Consolas,Menlo,monospace;font-weight:600;color:#1F4A5A;"">24 hours</span>.
          </span>
        </td></tr>
      </table>

      {Divider()}

      {InfoBox("Didn't create a WinPlus account? You can safely ignore this email.")}" : $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 8px 32px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            Salut <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, voici ton code à 6 chiffres pour activer ton compte WinPlus. Saisis-le dans l'application pour continuer.
          </p>
        </td></tr>
      </table>

      {OtpBlock(verificationCode)}

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 32px;"">
          <span style=""font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;"">
            Ce code expire dans <span style=""font-family:'SFMono-Regular',Consolas,Menlo,monospace;font-weight:600;color:#1F4A5A;"">24 heures</span>.
          </span>
        </td></tr>
      </table>

      {Divider()}

      {InfoBox("Tu n'as pas créé de compte WinPlus&nbsp;? Tu peux ignorer cet e-mail en toute sécurité.")}";

        var html = Wrapper(
            isEn ? "Email verification" : "Vérification d'email",
            isEn ? "Verify your email address" : "Vérifie ton adresse email",
            body, _logoUrl, locale: locale);
        return await SendGenericEmailAsync(email, isEn ? "Your WinPlus verification code" : "Ton code de vérification WinPlus", html, NotificationCategory.Transactional);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  EMAIL : Réinitialisation du mot de passe
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<bool> SendPasswordResetAsync(string email, string firstName, string resetToken, string locale = "fr")
    {
        var isEn = IsEn(locale);
        // Jeton en segment de chemin, pas en query string : il ne fuite ainsi ni
        // dans les journaux d'accès ni dans l'en-tête Referer des pages tierces.
        var resetUrl = $"{_frontendUrl}/reset-password/{Uri.EscapeDataString(resetToken)}";
        var body = isEn ? $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 4px 32px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            Hello <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, you requested to reset your WinPlus password. The link below is valid for <strong style=""color:#1F4A5A;"">1&nbsp;hour</strong>.
          </p>
        </td></tr>
      </table>

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 18px;"">
          {Button("Reset my password", resetUrl)}
        </td></tr>
      </table>

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 32px;"">
          <p style=""margin:0 0 6px;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:12px;color:#97AAB2;text-align:center;"">Or copy this link into your browser:</p>
          <p style=""margin:0;font-size:12px;text-align:center;word-break:break-all;""><a href=""{resetUrl}"" style=""color:#3471A0;"">{resetUrl}</a></p>
        </td></tr>
      </table>

      {Divider()}

      {WarningBox("Didn't request this?", "Your account remains secure: just ignore this email.")}" : $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 4px 32px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            Bonjour <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, vous avez demandé à réinitialiser votre mot de passe WinPlus. Le lien ci-dessous est valable <strong style=""color:#1F4A5A;"">1&nbsp;heure</strong>.
          </p>
        </td></tr>
      </table>

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 18px;"">
          {Button("Réinitialiser mon mot de passe", resetUrl)}
        </td></tr>
      </table>

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 32px;"">
          <p style=""margin:0 0 6px;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:12px;color:#97AAB2;text-align:center;"">Ou copiez ce lien dans votre navigateur&nbsp;:</p>
          <p style=""margin:0;font-size:12px;text-align:center;word-break:break-all;""><a href=""{resetUrl}"" style=""color:#3471A0;"">{resetUrl}</a></p>
        </td></tr>
      </table>

      {Divider()}

      {WarningBox("Vous n'avez pas fait cette demande&nbsp;?", "Votre compte reste en sécurité  ignorez simplement cet e-mail.")}";

        var html = Wrapper(
            isEn ? "Account security" : "Sécurité du compte",
            isEn ? "Reset your password" : "Réinitialise ton mot de passe",
            body, _logoUrl, locale: locale);
        return await SendGenericEmailAsync(email, isEn ? "Reset your WinPlus password" : "Réinitialisation de votre mot de passe WinPlus", html, NotificationCategory.Transactional);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  EMAIL : Mot de passe modifié
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<bool> SendPasswordChangedAsync(string email, string firstName, string locale = "fr")
    {
        var isEn = IsEn(locale);
        var body = $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 4px 28px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            {(isEn ? "Hello" : "Bonjour")} <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, {(isEn ? "the password of your WinPlus account has been changed successfully." : "le mot de passe de votre compte WinPlus a bien été modifié avec succès.")}
          </p>
        </td></tr>
      </table>

      {(isEn ? WarningBox("Wasn't you?", "Contact our support right away to secure your account.") : WarningBox("Ce n'était pas vous&nbsp;?", "Contactez immédiatement notre support pour sécuriser votre compte."))}

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:24px 0 0;"">
          {(isEn ? Button("Contact support", "https://winplus.cm/en/support") : Button("Contacter le support", "https://winplus.cm/support"))}
        </td></tr>
      </table>";

        var html = Wrapper(isEn ? "Account security" : "Sécurité du compte", isEn ? "Password changed" : "Mot de passe modifié", body, _logoUrl, locale: locale);
        return await SendGenericEmailAsync(email, isEn ? "Your WinPlus password has been changed" : "Votre mot de passe WinPlus a été modifié", html, NotificationCategory.Transactional);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  EMAIL : Nouvelle connexion détectée
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<bool> SendNewDeviceLoginAsync(string email, string firstName, string deviceName, string ipAddress, string locale = "fr")
    {
        var isEn = IsEn(locale);
        var time = DateTime.UtcNow.ToString(isEn ? "dd/MM/yyyy 'at' HH:mm" : "dd/MM/yyyy à HH:mm") + " UTC";
        var body = $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 4px 28px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            {(isEn ? "Hello" : "Bonjour")} <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, {(isEn ? "someone signed in to your WinPlus account from a new device." : "une connexion a été effectuée depuis un nouvel appareil sur votre compte WinPlus.")}
          </p>
        </td></tr>
      </table>

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td style=""background-color:#FBF8F2;border:1px solid #E8E0CE;border-radius:14px;padding:8px 22px;margin:0 0 28px;"">
          <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
            <tr>
              <td style=""padding:12px 0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;border-bottom:1px solid #E8E0CE;"">{(isEn ? "Device" : "Appareil")}</td>
              <td style=""padding:12px 0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;font-weight:600;color:#0F2A35;text-align:right;border-bottom:1px solid #E8E0CE;"">{EscapeHtml(deviceName)}</td>
            </tr>
            <tr>
              <td style=""padding:12px 0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;border-bottom:1px solid #E8E0CE;"">{(isEn ? "IP address" : "Adresse IP")}</td>
              <td style=""padding:12px 0;font-family:'SFMono-Regular',Consolas,Menlo,monospace;font-size:13px;font-weight:600;color:#0F2A35;text-align:right;border-bottom:1px solid #E8E0CE;"">{EscapeHtml(ipAddress)}</td>
            </tr>
            <tr>
              <td style=""padding:12px 0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;"">Date</td>
              <td style=""padding:12px 0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;font-weight:600;color:#0F2A35;text-align:right;"">{time}</td>
            </tr>
          </table>
        </td></tr>
      </table>

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:28px 0 0;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;line-height:1.6;color:#4E7280;text-align:center;"">
            {(isEn ? @"<strong style=""color:#1F4A5A;"">Was it you?</strong> No action needed.<br>
            <strong style=""color:#1F4A5A;"">Wasn't you?</strong> Change your password right away." : @"<strong style=""color:#1F4A5A;"">C'était vous&nbsp;?</strong> Aucune action requise.<br>
            <strong style=""color:#1F4A5A;"">Ce n'était pas vous&nbsp;?</strong> Changez immédiatement votre mot de passe.")}
          </p>
        </td></tr>
      </table>";

        var html = Wrapper(isEn ? "Account security" : "Sécurité du compte", isEn ? "New sign-in detected" : "Nouvelle connexion détectée", body, _logoUrl, locale: locale);
        return await SendGenericEmailAsync(email, isEn ? "New sign-in to your WinPlus account" : "Nouvelle connexion sur votre compte WinPlus", html, NotificationCategory.Transactional);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  EMAIL : Code 2FA (code à 6 chiffres)
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<bool> SendTwoFactorCodeAsync(string email, string firstName, string code, string locale = "fr")
    {
        var isEn = IsEn(locale);
        var body = $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 8px 32px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            {(isEn ? "Hi" : "Salut")} <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, {(isEn ? "here is your two-factor authentication code. Enter it to finish signing in." : "voici ton code de double authentification. Saisis-le pour finaliser ta connexion.")}
          </p>
        </td></tr>
      </table>

      {OtpBlock(code)}

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 32px;"">
          <span style=""font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;"">
            {(isEn ? "This code expires in" : "Ce code expire dans")} <span style=""font-family:'SFMono-Regular',Consolas,Menlo,monospace;font-weight:600;color:#1F4A5A;"">5 minutes</span>.
          </span>
        </td></tr>
      </table>

      {Divider()}

      {InfoBox(isEn ? "Didn't try to sign in? Ignore this email and check your account security." : "Tu n'as pas tenté de te connecter&nbsp;? Ignore cet e-mail et vérifie la sécurité de ton compte.")}";

        var html = Wrapper(isEn ? "Two-factor authentication" : "Double authentification", isEn ? "Your sign-in code" : "Ton code de connexion", body, _logoUrl, locale: locale);
        return await SendGenericEmailAsync(email, isEn ? "Your WinPlus sign-in code" : "Ton code de connexion WinPlus", html, NotificationCategory.Transactional);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  EMAIL : Vérification changement d'e-mail (code à 6 chiffres)
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<bool> SendEmailChangeVerificationAsync(string email, string firstName, string verificationCode, string locale = "fr")
    {
        var isEn = IsEn(locale);
        var body = isEn ? $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 8px 32px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            Hi <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, you requested to change your email address. Here is your code to confirm this new address.
          </p>
        </td></tr>
      </table>

      {OtpBlock(verificationCode)}

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 32px;"">
          <span style=""font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;"">
            This code expires in <span style=""font-family:'SFMono-Regular',Consolas,Menlo,monospace;font-weight:600;color:#1F4A5A;"">24 hours</span>.
          </span>
        </td></tr>
      </table>

      {Divider()}

      {InfoBox("Didn't request this? Ignore this email: your current address stays unchanged.")}" : $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 8px 32px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            Salut <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, tu as demandé à changer ton adresse e-mail. Voici ton code pour confirmer cette nouvelle adresse.
          </p>
        </td></tr>
      </table>

      {OtpBlock(verificationCode)}

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 32px;"">
          <span style=""font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;"">
            Ce code expire dans <span style=""font-family:'SFMono-Regular',Consolas,Menlo,monospace;font-weight:600;color:#1F4A5A;"">24 heures</span>.
          </span>
        </td></tr>
      </table>

      {Divider()}

      {InfoBox("Tu n'as pas fait cette demande&nbsp;? Ignore cet e-mail : ton adresse actuelle reste inchangée.")}";

        var html = Wrapper(
            isEn ? "Email change" : "Changement d'email",
            isEn ? "Confirm your new address" : "Confirme ta nouvelle adresse",
            body, _logoUrl, locale: locale);
        return await SendGenericEmailAsync(email, isEn ? "Verify your new WinPlus email" : "Vérification de votre nouvel e-mail WinPlus", html, NotificationCategory.Transactional);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  EMAIL : Confirmation de paiement
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<bool> SendPaymentConfirmationAsync(string email, string firstName, decimal amount, string reference, DateTime completedAt, IEnumerable<(string Title, int SubjectId)>? items = null, string locale = "fr")
    {
        var isEn = IsEn(locale);
        var formattedAmount = amount.ToString("N0").Replace(",", " ");
        var formattedDate   = completedAt.ToString(isEn ? "dd/MM/yyyy 'at' HH:mm" : "dd/MM/yyyy à HH:mm") + " UTC";

        // ── Liste des épreuves achetées ──────────────────────────────────────
        var itemsList = items?.ToList() ?? new List<(string Title, int SubjectId)>();
        var itemsHtml = new StringBuilder();
        if (itemsList.Count > 0)
        {
            itemsHtml.Append($@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td style=""padding:0 0 8px;"">
          <p style=""margin:0;font-family:Arial,sans-serif;font-size:12px;font-weight:700;letter-spacing:0.09em;color:#4E7280;text-transform:uppercase;"">{(isEn ? "Papers purchased" : "Épreuves achetées")}</p>
        </td></tr>
      </table>");
            foreach (var (title, subjectId) in itemsList)
            {
                var subjectUrl = isEn ? $"https://winplus.cm/en/catalog/{subjectId}" : $"https://winplus.cm/catalog/{subjectId}";
                itemsHtml.Append($@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"" style=""margin-bottom:8px;"">
        <tr>
          <td style=""background-color:#F9F6EE;border:1px solid #E8E0CE;border-radius:12px;padding:14px 16px;"">
            <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0""><tr>
              <td style=""font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:14px;font-weight:600;color:#0F2A35;vertical-align:middle;"">{EscapeHtml(title)}</td>
              <td align=""right"" style=""white-space:nowrap;padding-left:12px;vertical-align:middle;"">
                <a href=""{subjectUrl}"" style=""display:inline-block;padding:7px 16px;background-color:#0F2A35;color:#6BCFC6;font-family:'Bricolage Grotesque',-apple-system,Arial,sans-serif;font-size:12px;font-weight:700;text-decoration:none;border-radius:8px;"">{(isEn ? "Download" : "Télécharger")}</a>
              </td>
            </tr></table>
          </td>
        </tr>
      </table>");
            }
            itemsHtml.Append(@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0""><tr><td style=""padding:8px 0 24px;""></td></tr></table>");
        }

        var body = $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 4px 28px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            {(isEn ? "Hello" : "Bonjour")} <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, {(isEn ? "your payment has been received and confirmed." : "votre paiement a bien été reçu et validé.")} {(isEn ? (itemsList.Count > 0 ? "Your papers are now ready to download." : "Your courses are now available.") : (itemsList.Count > 0 ? "Vos épreuves sont maintenant disponibles au téléchargement." : "Vos cours sont maintenant accessibles."))}
          </p>
        </td></tr>
      </table>

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td style=""background-color:#EBF8F6;border:1px solid #D6F1ED;border-radius:16px;padding:24px;margin:0 0 28px;"">
          <p style=""margin:0 0 16px;font-family:Arial,sans-serif;font-size:12px;font-weight:700;letter-spacing:0.09em;color:#1E8077;text-transform:uppercase;"">{(isEn ? "Payment receipt" : "Reçu de paiement")}</p>
          <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
            <tr>
              <td style=""padding:10px 0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;border-bottom:1px solid #D6F1ED;"">{(isEn ? "Reference" : "Référence")}</td>
              <td style=""padding:10px 0;font-family:'SFMono-Regular',Consolas,Menlo,monospace;font-size:13px;font-weight:600;color:#0F2A35;text-align:right;border-bottom:1px solid #D6F1ED;"">{EscapeHtml(reference)}</td>
            </tr>
            <tr>
              <td style=""padding:10px 0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;border-bottom:1px solid #D6F1ED;"">Date</td>
              <td style=""padding:10px 0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;font-weight:600;color:#0F2A35;text-align:right;border-bottom:1px solid #D6F1ED;"">{formattedDate}</td>
            </tr>
            <tr>
              <td style=""padding:10px 0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;"">{(isEn ? "Status" : "Statut")}</td>
              <td style=""padding:10px 0;text-align:right;"">
                <span style=""display:inline-block;background-color:#0F2A35;color:#6BCFC6;padding:4px 12px;border-radius:99px;font-family:Arial,sans-serif;font-size:11px;font-weight:700;"">{(isEn ? "Confirmed" : "Confirmé")}</span>
              </td>
            </tr>
            <tr>
              <td style=""padding:16px 0 0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;"">{(isEn ? "Total amount" : "Montant total")}</td>
              <td style=""padding:16px 0 0;text-align:right;font-family:'Bricolage Grotesque',-apple-system,'Helvetica Neue',Arial,sans-serif;font-size:26px;font-weight:700;color:#0F2A35;"">{formattedAmount} <span style=""font-size:14px;color:#259A8E;"">XAF</span></td>
            </tr>
          </table>
        </td></tr>
      </table>

      {itemsHtml}

      {Divider()}

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 8px;"">
          <p style=""margin:0 0 16px;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#4E7280;text-align:center;"">{(isEn ? "Find all your papers in your personal space." : "Retrouvez toutes vos épreuves dans votre espace personnel.")}</p>
          {(isEn ? Button("Go to my papers", "https://winplus.cm/dashboard") : Button("Accéder à mes épreuves", "https://winplus.cm/dashboard"))}
        </td></tr>
      </table>";

        var html = Wrapper(isEn ? "Payment" : "Paiement", isEn ? "Payment confirmed" : "Paiement confirmé", body, _logoUrl, "#1F9D6E", locale);
        return await SendGenericEmailAsync(email, isEn ? $"Payment receipt: {formattedAmount} XAF" : $"Reçu de paiement  {formattedAmount} XAF", html, NotificationCategory.Transactional);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  EMAIL : Rappel expiration abonnement
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<bool> SendSubscriptionExpiryReminderAsync(string email, string firstName, DateTime expiryDate, string locale = "fr")
    {
        var isEn = IsEn(locale);
        var formattedDate = expiryDate.ToString("dd MMMM yyyy", new System.Globalization.CultureInfo(isEn ? "en-GB" : "fr-FR"));

        var body = $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 4px 24px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            {(isEn ? $@"Hello <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, your WinPlus subscription expires in <strong style=""color:#1F4A5A;"">3 days</strong>, on <strong style=""color:#1F4A5A;"">{formattedDate}</strong>. Renew it to keep access to your courses without interruption." : $@"Bonjour <strong style=""color:#1F4A5A;"">{EscapeHtml(firstName)}</strong>, votre abonnement WinPlus arrive à expiration dans <strong style=""color:#1F4A5A;"">3 jours</strong>, le <strong style=""color:#1F4A5A;"">{formattedDate}</strong>. Renouvelez-le pour continuer à accéder à vos cours sans interruption.")}
          </p>
        </td></tr>
      </table>

      {(isEn ? WarningBox("Only 3 days left", "Renew before your access is suspended.") : WarningBox("Plus que 3 jours", "Renouvelez avant la suspension de votre accès."))}

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:24px 0 28px;"">
          {(isEn ? Button("Renew my subscription", "https://winplus.cm/en/pricing") : Button("Renouveler mon abonnement", "https://winplus.cm/pricing"))}
        </td></tr>
      </table>

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;color:#97AAB2;text-align:center;"">
            {(isEn ? @"Need help? <a href=""https://winplus.cm/en/support"" style=""color:#259A8E;font-weight:600;"">Contact our support</a>." : @"Besoin d'aide&nbsp;? <a href=""https://winplus.cm/support"" style=""color:#259A8E;font-weight:600;"">Contactez notre support</a>.")}
          </p>
        </td></tr>
      </table>";

        var html = Wrapper(isEn ? "Subscription" : "Abonnement", isEn ? "Your subscription expires soon" : "Ton abonnement expire bientôt", body, _logoUrl, locale: locale);
        // Partie 12.3 : rappel (pas une transaction) soumis à la préférence
        // « Notifications par e-mail ». HYPOTHÈSE À VALIDER : catégorie General
        // (canal e-mail seul), comme les rapports parent/institution.
        return await SendGenericEmailAsync(email, isEn ? "Your WinPlus subscription expires in 3 days" : "Votre abonnement WinPlus expire dans 3 jours", html, NotificationCategory.General);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  ENVOI GÉNÉRIQUE
    // ─────────────────────────────────────────────────────────────────────────
    public Task<bool> SendGenericEmailAsync(string to, string subject, string htmlContent, NotificationCategory category)
        => SendGenericEmailAsync(to, subject, htmlContent, category, null);

    public async Task<bool> SendGenericEmailAsync(string to, string subject, string htmlContent, NotificationCategory category, string? replyTo)
    {
        // Point unique de vérification des préférences e-mail (Partie 12.3) : tout
        // envoi traverse cette méthode, les émetteurs n'ont qu'à déclarer la
        // catégorie. Le transactionnel n'est jamais filtré. FilterEmailsAsync
        // envoie par défaut si les préférences sont illisibles ou si l'adresse
        // n'a pas de compte.
        if (category != NotificationCategory.Transactional)
        {
            var allowed = await _preferences.FilterEmailsAsync(new[] { to }, category);
            if (allowed.Count == 0)
            {
                _logger.LogInformation("Email non envoyé à {Recipient} : désactivé par les préférences ({Category})", EmailDelivery.MaskAddress(to), category);
                return false;
            }
        }

        // Adresse en erreur définitive ou plainte : plus aucun e-mail, de compte compris.
        if (_suppressions != null && await _suppressions.IsSuppressedAsync(to))
        {
            _logger.LogWarning("Email non envoyé à {Recipient} : adresse bloquée (erreur définitive ou plainte)", EmailDelivery.MaskAddress(to));
            return false;
        }

        // Désabonnement : lien propre au destinataire, dans le message et dans ses en-têtes.
        var unsubscribe = category == NotificationCategory.Transactional || _unsubscribe == null
            ? null : await _unsubscribe.CreateAsync(to, category);
        if (category != NotificationCategory.Transactional)
            htmlContent = EmailUnsubscribeService.AddFooterLink(htmlContent, unsubscribe);

        // Intégration : tout part vers EMAIL_REDIRECT_TO (destinataire d'origine
        // dans le sujet), ou rien ne part si la variable est vide.
        var routed = _routing.Route(to, subject);
        if (routed == null)
        {
            _logger.LogInformation("Email d'intégration non envoyé (EMAIL_REDIRECT_TO vide) : {Recipient}", EmailDelivery.MaskAddress(to));
            return true;
        }
        (to, subject) = routed.Value;

        return await _delivery.SendAsync($"{_fromName} <{_fromEmail}>", to, subject, htmlContent, replyTo, unsubscribe?.OneClickUrl);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  EMAIL : Reconfirmation périodique mobile (style WhatsApp  tous les 30-45 jours)
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<bool> SendPeriodicConfirmationAsync(string email, string firstName, string code, string locale = "fr")
    {
        var isEn = IsEn(locale);
        var body = $@"
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 8px 24px;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;font-size:15px;line-height:1.6;color:#4E7280;text-align:center;"">
            {(isEn ? $@"Hello <strong>{EscapeHtml(firstName)}</strong>,<br>
            to secure your WinPlus access, enter this code in the app.<br>
            It expires in <strong>10 minutes</strong>." : $@"Bonjour <strong>{EscapeHtml(firstName)}</strong>,<br>
            pour sécuriser ton accès WinPlus, saisis ce code dans l'application.<br>
            Il expire dans <strong>10 minutes</strong>.")}
          </p>
        </td></tr>
      </table>

      {OtpBlock(code)}

      {InfoBox(isEn ? "If you didn't open the WinPlus app, ignore this email. Your account is safe." : "Si tu n'as pas ouvert l'application WinPlus, ignore cet email. Ton compte est en sécurité.")}

      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"" style=""margin-top:24px;"">
        <tr><td style=""padding-top:16px;border-top:1px solid #E8E0CE;"">
          <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:12px;line-height:1.6;color:#97AAB2;text-align:center;"">
            {(isEn ? "This check is required periodically to keep your account secure." : "Cette vérification est requise périodiquement pour maintenir la sécurité de ton compte.")}
          </p>
        </td></tr>
      </table>";

        var html = Wrapper(isEn ? "Security check" : "Vérification de sécurité", isEn ? "Confirm it's you" : "Confirme ton identité", body, _logoUrl, locale: locale);
        return await SendGenericEmailAsync(email, isEn ? "Your WinPlus confirmation code" : "Ton code de confirmation WinPlus", html, NotificationCategory.Transactional);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  IDENTITÉ VISUELLE  logo WinPlus encodé en base64 (autonome, sans hébergement)
    // ─────────────────────────────────────────────────────────────────────────

    // Police d'affichage WinPlus + responsive (petits écrans)  injecté dans le <head>.
    // Constante "plain" (pas d'interpolation) : les accolades CSS restent littérales, sans échappement.
    private const string HeadStyles = @"<style>
  @import url('https://fonts.googleapis.com/css2?family=Bricolage+Grotesque:wght@500;700&family=Instrument+Serif:ital@1&display=swap');
  html, body { margin:0 !important; padding:0 !important; height:100% !important; width:100% !important; }
  table, td { mso-table-lspace:0pt; mso-table-rspace:0pt; border-collapse:collapse !important; }
  img { border:0; outline:none; text-decoration:none; -ms-interpolation-mode:bicubic; display:block; }
  a { text-decoration:none; }
  body { -webkit-font-smoothing:antialiased; }

  @media only screen and (max-width:600px) {
    .email-container { width:100% !important; }
    .stack-px        { padding-left:18px !important; padding-right:18px !important; }
    .card-padding    { padding:36px 24px 30px !important; }
    .otp-cell        { width:40px !important; height:50px !important; font-size:22px !important; }
    .otp-spacer      { width:7px !important; }
    .headline        { font-size:21px !important; }
  }

  @media only screen and (max-width:380px) {
    .card-padding    { padding:30px 16px 26px !important; }
    .otp-cell        { width:32px !important; height:44px !important; font-size:18px !important; }
    .otp-spacer      { width:4px !important; }
    .headline        { font-size:19px !important; }
  }
</style>";

    // ─────────────────────────────────────────────────────────────────────────
    //  HELPERS PRIVÉS  composants visuels réutilisables
    // ─────────────────────────────────────────────────────────────────────────

    private static string EscapeHtml(string? value)
        => System.Net.WebUtility.HtmlEncode(value ?? string.Empty);

    /// <summary>Construit les cases de code à 6 chiffres (calque exact de l'UI produit VerifyCode).</summary>
    private static string OtpBlock(string code)
    {
        var safeCode = EscapeHtml(code ?? string.Empty);
        var sb = new StringBuilder();

        for (int i = 0; i < safeCode.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(@"<td class=""otp-spacer"" style=""width:9px;font-size:1px;"">&nbsp;</td>");
            }

            sb.Append($@"<td class=""otp-cell"" align=""center"" valign=""middle"" style=""width:48px;height:56px;border:1px solid #C8D2D6;border-radius:10px;background-color:#FFFFFF;"">
                  <span style=""font-family:'Bricolage Grotesque',-apple-system,'Helvetica Neue',Arial,sans-serif;font-size:28px;font-weight:500;color:#0F2A35;"">{safeCode[i]}</span>
                </td>");
        }

        return $@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td align=""center"" style=""padding:0 0 24px;"">
          <table role=""presentation"" cellpadding=""0"" cellspacing=""0"" border=""0""><tr>{sb}</tr></table>
        </td></tr>
      </table>";
    }

    /// <summary>Bouton d'action principal (ink-900 / texte teal clair), identique au .btn-primary de l'app.</summary>
    private static string Button(string label, string url)
        => $@"<a href=""{url}""
         style=""display:inline-block;padding:15px 36px;background-color:#0F2A35;color:#6BCFC6;
                font-family:'Bricolage Grotesque',-apple-system,'Helvetica Neue',Arial,sans-serif;
                text-decoration:none;border-radius:10px;font-weight:700;font-size:15px;letter-spacing:0.01em;"">
        {EscapeHtml(label)}
      </a>";

    /// <summary>Trait de séparation discret (border tokens de l'app).</summary>
    private static string Divider()
        => @"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td style=""border-top:1px solid #E8E0CE;padding:0 0 24px;font-size:1px;line-height:1px;"">&nbsp;</td></tr>
      </table>";

    /// <summary>Encart informatif neutre (teal-50 / teal-100)  pour les notices "ce n'était pas toi".</summary>
    private static string InfoBox(string message)
        => $@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td style=""background-color:#EBF8F6;border:1px solid #D6F1ED;border-radius:14px;padding:16px 18px;"">
          <table role=""presentation"" cellpadding=""0"" cellspacing=""0"" border=""0"" width=""100%""><tr>
            <td width=""22"" valign=""top"" style=""padding-right:10px;""><span style=""font-family:Arial,sans-serif;font-size:15px;color:#1E8077;"">&#9432;</span></td>
            <td><p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;line-height:1.55;color:#1F4A5A;"">{message}</p></td>
          </tr></table>
        </td></tr>
      </table>";

    /// <summary>Encart d'alerte (gold/ambre)  pour les notices de sécurité plus appuyées.</summary>
    private static string WarningBox(string title, string message)
        => $@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
        <tr><td style=""background-color:#FBF3E3;border:1px solid #EAD9B0;border-radius:14px;padding:16px 18px;"">
          <table role=""presentation"" cellpadding=""0"" cellspacing=""0"" border=""0"" width=""100%""><tr>
            <td width=""22"" valign=""top"" style=""padding-right:10px;""><span style=""font-family:Arial,sans-serif;font-size:15px;color:#B07A1A;"">&#9888;</span></td>
            <td><p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:13px;line-height:1.55;color:#7A5413;""><strong>{title}</strong><br>{message}</p></td>
          </tr></table>
        </td></tr>
      </table>";

    /// <summary>
    /// Enveloppe chaque e-mail dans le layout WinPlus :
    ///  – logo réel + wordmark "Win+" (Bricolage Grotesque / Instrument Serif)
    ///  – carte blanche arrondie centrée, eyebrow + titre + contenu
    ///  – pied de page avec liens, support@winplus.cm
    ///  – entièrement responsive (petits écrans / mobile)
    /// </summary>
    /// <summary>Lot 10.6 : "en" (ou "en-GB"...) donne l'anglais, tout le reste le français.</summary>
    private static bool IsEn(string? locale) =>
        !string.IsNullOrWhiteSpace(locale) && locale.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);

    private static string Wrapper(string eyebrow, string headline, string bodyHtml, string logoUrl, string accentColor = "#259A8E", string locale = "fr")
    {
        // Lot 10.6 : langue du destinataire (User.Locale). Le français reste le texte historique.
        var isEn = IsEn(locale);
        return $@"<!DOCTYPE html>
<html lang=""{(isEn ? "en" : "fr")}"" xmlns=""http://www.w3.org/1999/xhtml"">
<head>
<meta charset=""UTF-8"">
<meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
<meta http-equiv=""X-UA-Compatible"" content=""IE=edge"">
<meta name=""color-scheme"" content=""light"">
<meta name=""supported-color-schemes"" content=""light"">
<title>{EscapeHtml(headline)}</title>
<!--[if mso]>
<noscript>
<xml><o:OfficeDocumentSettings><o:PixelsPerInch>96</o:PixelsPerInch><o:AllowPNG/></o:OfficeDocumentSettings></xml>
</noscript>
<![endif]-->
{HeadStyles}
</head>
<body style=""margin:0;padding:0;background-color:#F6F0E4;"">

  <div style=""display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#F6F0E4;"">
    {EscapeHtml(headline)}  WinPlus&nbsp;&zwnj;&nbsp;&zwnj;&nbsp;&zwnj;&nbsp;&zwnj;&nbsp;&zwnj;
  </div>

  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"" style=""background-color:#F6F0E4;"">
    <tr>
      <td align=""center"" class=""stack-px"" style=""padding:40px 16px;"">

        <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" border=""0"" class=""email-container"" style=""width:600px;max-width:600px;"">

          <!-- Logo + wordmark -->
          <tr>
            <td align=""center"" style=""padding:0 0 28px;"">
              <table role=""presentation"" cellpadding=""0"" cellspacing=""0"" border=""0"">
                <tr>
                  <td style=""padding:0 10px 0 0;vertical-align:middle;"">
                    <!-- alt vide : si l'URL renvoie 404, le client de messagerie
                         n'affiche ni icone d'image cassee ni texte de repli.
                         Le wordmark ""Win+"" a droite porte alors seul l'identite. -->
                    <img src=""{logoUrl}"" width=""44"" alt="""" style=""display:block;width:44px;max-width:44px;height:auto;border:0;outline:none;text-decoration:none;"">
                  </td>
                  <td style=""vertical-align:middle;"">
                    <span style=""font-family:'Bricolage Grotesque',-apple-system,'Helvetica Neue',Arial,sans-serif;font-size:20px;font-weight:700;color:#0F2A35;letter-spacing:-0.02em;"">Win<em style=""font-family:'Instrument Serif',Georgia,serif;font-style:italic;color:#259A8E;"">+</em></span>
                  </td>
                </tr>
              </table>
            </td>
          </tr>

          <!-- Carte principale -->
          <tr>
            <td class=""card-padding"" style=""background-color:#FFFFFF;border-radius:24px;padding:48px 44px 40px;box-shadow:0 12px 32px rgba(23,65,82,0.10);"">

              <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
                <tr><td align=""center"" style=""padding:0 0 16px;"">
                  <span style=""font-family:Arial,sans-serif;font-size:12px;font-weight:700;color:{accentColor};letter-spacing:0.09em;text-transform:uppercase;"">{EscapeHtml(eyebrow)}</span>
                </td></tr>
              </table>

              <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
                <tr><td align=""center"" style=""padding:0 0 28px;"">
                  <h1 class=""headline"" style=""margin:0;font-family:'Bricolage Grotesque',-apple-system,'Helvetica Neue',Arial,sans-serif;font-size:26px;line-height:1.25;font-weight:700;color:#0F2A35;letter-spacing:-0.02em;"">{EscapeHtml(headline)}</h1>
                </td></tr>
              </table>

              {bodyHtml}

            </td>
          </tr>

          <!-- Pied de page -->
          <tr>
            <td align=""center"" style=""padding:32px 24px 8px;"">
              <p style=""margin:0 0 6px;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:12px;color:#97AAB2;"">
                {(isEn ? "Need help?" : "Besoin d'aide&nbsp;?")} <a href=""mailto:support@winplus.cm"" style=""color:#3471A0;font-weight:500;"">support@winplus.cm</a>
              </p>
              <p style=""margin:0 0 14px;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:12px;color:#97AAB2;"">
                <a href=""{(isEn ? "https://winplus.cm/en/privacy" : "https://winplus.cm/privacy")}"" style=""color:#97AAB2;text-decoration:underline;"">{(isEn ? "Privacy" : "Confidentialité")}</a>
                &nbsp;·&nbsp;
                <a href=""https://winplus.cm"" style=""color:#97AAB2;text-decoration:underline;"">winplus.cm</a>
              </p>
              <p style=""margin:0;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:11px;color:#C8D2D6;"">
                © {DateTime.UtcNow.Year} WinPlus. {(isEn ? "All rights reserved." : "Tous droits réservés.")}
              </p>
            </td>
          </tr>

        </table>

      </td>
    </tr>
  </table>

</body>
</html>";
    }
}
/// <summary>
/// Acheminement des e-mails selon l'environnement. Production (WINPLUS_ENV
/// absent) : envoi normal au destinataire, EMAIL_REDIRECT_TO ignoré.
/// Intégration (WINPLUS_ENV=integration) : les adresses anonymisées
/// « …@integration.winplus.cm » n'existent pas ; chaque e-mail part vers
/// EMAIL_REDIRECT_TO avec le sujet « [INTÉGRATION → destinataire] sujet »,
/// et rien n'est envoyé si EMAIL_REDIRECT_TO est vide.
/// </summary>
public sealed class EmailRouting
{
    public const string RedirectVariable = "EMAIL_REDIRECT_TO";

    public bool IsIntegration { get; }
    public string? RedirectTo { get; }

    public EmailRouting(bool isIntegration, string? redirectTo)
    {
        IsIntegration = isIntegration;
        RedirectTo = string.IsNullOrWhiteSpace(redirectTo) ? null : redirectTo.Trim();
    }

    public static EmailRouting From(IConfiguration configuration) =>
        new(DeploymentEnvironment.IsIntegration(configuration), configuration[RedirectVariable]);

    /// <summary>Destinataire et sujet réels, ou null s'il ne faut rien envoyer.</summary>
    public (string To, string Subject)? Route(string to, string subject)
    {
        if (!IsIntegration) return (to, subject);
        if (RedirectTo == null) return null;
        return (RedirectTo, $"[INTÉGRATION → {to}] {subject}");
    }
}
