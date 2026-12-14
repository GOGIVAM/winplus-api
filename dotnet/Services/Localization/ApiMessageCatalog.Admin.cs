namespace Backend.Services.Localization;

public static partial class ApiMessageCatalog
{
    /// <summary>
    /// Espace d'administration et marketing. L'interface d'administration est toujours en français ; les rédactions
    /// anglaises servent aux clients qui appelleraient ces routes dans une autre langue, et les codes aux outils.
    /// </summary>
    private static void RegisterAdmin()
    {
        // Motifs et contrôles communs
        AddPattern("admin.reason_min_length_action", "Un motif d'au moins {0} caractères est obligatoire pour cette action.",
            "A reason of at least {0} characters is required for this action.");
        AddPattern("admin.reject_reason_author", "Le motif du rejet est obligatoire ({0} caractères au moins) : il est envoyé à l'auteur.",
            "A rejection reason is required (at least {0} characters): it is sent to the author.");
        Add("admin.reason_required", "Motif obligatoire.", "A reason is required.");
        Add("admin.status_invalid_or_account_missing", "Statut invalide ou compte introuvable.", "Invalid status or account not found.");
        Add("admin.no_id_given", "Aucun identifiant fourni.", "No identifier was given.");
        Add("admin.bulk_max_documents", "200 documents maximum par validation groupée.", "200 documents at most per bulk approval.");
        Add("admin.action_approve_or_reject", "Action attendue : approve ou reject.", "Expected action: approve or reject.");
        Add("admin.log_not_found", "Journal introuvable.", "Log not found.");

        // Contenus et validation
        Add("admin.content_not_pending", "Ce contenu n'est plus en attente de validation.", "This content is no longer awaiting review.");
        Add("admin.content_required", "Contenu requis.", "Content is required.");
        Add("admin.document_already_handled", "Ce document a déjà été traité.", "This document has already been handled.");
        Add("admin.diploma_approved", "Diplôme approuvé.", "Diploma approved.");
        Add("admin.diploma_rejected", "Diplôme rejeté.", "Diploma rejected.");
        Add("admin.file_required", "Fichier requis.", "A file is required.");
        Add("admin.file_max_50mb", "Le fichier dépasse la limite de 50 Mo.", "The file exceeds the 50 MB limit.");
        Add("admin.pdf_only", "Seuls les fichiers PDF sont acceptés.", "Only PDF files are accepted.");
        Add("admin.no_exam_for_subject", "Aucun examen trouvé pour ce sujet.", "No exam found for this subject.");
        Add("admin.file_url_required", "URL du fichier requise.", "File URL is required.");
        Add("admin.pdf_from_storage_only", "Le fichier doit être un PDF envoyé sur le stockage WinPlus.", "The file must be a PDF uploaded to WinPlus storage.");
        Add("admin.insights_timeout", "La génération d'insights a pris trop de temps. Réessayez dans quelques instants.",
            "Generating insights took too long. Try again in a few moments.");
        Add("admin.title_empty", "Le titre ne peut pas être vide.", "The title cannot be empty.");
        Add("admin.price_negative", "Le prix ne peut pas être négatif.", "The price cannot be negative.");

        // E-mails et messages de support
        Add("admin.target_unknown", "Cible inconnue.", "Unknown target.");
        Add("admin.subject_line_required", "Objet requis (300 caractères au maximum).", "A subject line is required (300 characters at most).");
        Add("admin.message_required", "Message requis.", "A message is required.");
        Add("admin.email_required_for_target", "Adresse e-mail requise pour la cible « adresse précise ».", "An email address is required for the “specific address” target.");
        AddPattern("admin.recipients_changed", "Le nombre de destinataires a changé ({0}). Confirmez à nouveau.", "The number of recipients has changed ({0}). Confirm again.");
        Add("admin.message_length", "Le contenu doit comporter entre 1 et 2000 caractères.", "The content must be between 1 and 2,000 characters long.");
        Add("admin.session_not_found", "Session introuvable.", "Session not found.");
        Add("admin.session_closed", "Cette session est clôturée et ne peut plus recevoir de messages.", "This session is closed and can no longer receive messages.");

        // Épreuves
        Add("admin.exam_publish_needs_document", "Impossible de publier une épreuve sans document.", "An exam paper cannot be published without a document.");
        AddPattern("admin.exam_in_use", "Épreuve rattachée à {0} quiz et {1} révision(s). Mettez-la à la corbeille au lieu de la supprimer.",
            "This exam paper is linked to {0} quiz and {1} revision sheet(s). Move it to the bin instead of deleting it.");
        Add("admin.no_exam_selected", "Aucune épreuve sélectionnée.", "No exam paper selected.");
        Add("admin.bulk_max_exams", "500 épreuves maximum par action groupée.", "500 exam papers at most per bulk action.");
        AddPattern("admin.action_unknown", "Action inconnue : {0}", "Unknown action: {0}");

        // Concours, albums, bibliothèque, traductions
        Add("admin.concours_not_found", "Concours introuvable.", "Competitive exam not found.");
        AddPattern("admin.concours_other_exists", "Une autre fiche {0} {1} existe déjà.", "Another entry {0} {1} already exists.");
        AddPattern("admin.concours_exists", "Une fiche {0} {1} existe déjà.", "An entry {0} {1} already exists.");
        Add("admin.text_too_long", "Texte trop long.", "The text is too long.");
        Add("admin.translation_unavailable_deferred",
            "La traduction automatique est indisponible pour le moment. Réessayez plus tard ; à l'enregistrement, les champs anglais vides seront traduits dès que WinAI répondra.",
            "Automatic translation is unavailable right now. Try again later; on saving, empty English fields will be translated as soon as WinAI responds.");
        AddPattern("admin.school_year_format", "Année scolaire mal formée : « {0} ». Format attendu : 2024-2025.", "Malformed school year: “{0}”. Expected format: 2024-2025.");
        AddPattern("admin.school_year_malformed", "Année scolaire mal formée : « {0} ».", "Malformed school year: “{0}”.");
        AddPattern("admin.album_schedule_locked", "Le paramétrage de {0} est déjà « {1} » : il ne peut plus être modifié.", "The settings for {0} are already “{1}”: they can no longer be changed.");
        AddPattern("admin.album_preview_status", "L'aperçu de {0} est déjà « {1} ».", "The preview for {0} is already “{1}”.");
        Add("admin.album_no_preview_pending", "Aucun aperçu en attente de diffusion pour cette année scolaire (déjà diffusé, ou pas encore généré).",
            "No preview is waiting to be released for this school year (already released, or not generated yet).");
        Add("admin.album_schedule_not_found", "Paramétrage introuvable.", "Settings not found.");
        Add("admin.album_preview_already_started", "L'aperçu a déjà été lancé par ailleurs.", "The preview has already been started elsewhere.");
        Add("admin.library_title_required", "Titre requis.", "A title is required.");
        Add("admin.library_type", "Type attendu : livre ou video.", "Expected type: livre or video.");
        Add("admin.library_no_file", "Aucun fichier : envoyez-le d'abord via /api/admin/uploads.", "No file: upload it first through /api/admin/uploads.");
        Add("admin.library_entry_not_found", "Fiche introuvable.", "Entry not found.");
        Add("admin.translation_started", "Traduction lancée en tâche de fond. Suivez l'avancement dans le résumé.", "Translation started in the background. Follow its progress in the summary.");
        Add("admin.label_type_unknown", "Type de libellé inconnu.", "Unknown label type.");
        Add("admin.labels_required", "Libellés français et anglais obligatoires (300 caractères au plus).", "French and English labels are required (300 characters at most).");
        Add("admin.label_exists", "Ce libellé existe déjà.", "This label already exists.");
        Add("admin.label_not_found", "Libellé introuvable.", "Label not found.");
        Add("admin.english_label_required", "Libellé anglais obligatoire (300 caractères au plus).", "The English label is required (300 characters at most).");

        // Téléversements
        Add("upload.filename_required", "Nom de fichier requis.", "A file name is required.");
        AddPattern("upload.extension_not_allowed", "Extension non autorisée ({0}).", "This extension is not allowed ({0}).");
        Add("upload.max_5gb", "Fichier trop volumineux (5 Go maximum).", "The file is too large (5 GB at most).");
        Add("upload.open_failed", "Impossible d'ouvrir le téléversement.", "The upload could not be opened.");
        Add("upload.key_and_id_required", "Key et uploadId requis.", "Key and uploadId are required.");
        Add("upload.part_number_out_of_range", "Numéro de partie hors limites.", "Part number out of range.");
        Add("upload.sign_failed", "Impossible de signer cette partie.", "This part could not be signed.");
        Add("upload.unknown_or_done", "Téléversement inconnu ou déjà finalisé.", "Unknown upload, or already completed.");
        Add("upload.state_unreadable", "Impossible de lire l'état du téléversement.", "The upload state could not be read.");
        Add("upload.no_part", "Aucune partie déclarée.", "No part was declared.");
        Add("upload.assemble_failed", "Assemblage du fichier impossible.", "The file could not be assembled.");
        Add("upload.use_multipart", "Au-delà de 25 Mo, utilisez l'envoi en plusieurs parties.", "Above 25 MB, use the multipart upload.");
        Add("upload.failed", "Téléversement impossible.", "The upload failed.");

        // Comptes
        Add("admin.superadmin_only", "Seul le superadministrateur peut agir sur un compte administrateur.", "Only the super administrator can act on an administrator account.");
        Add("admin.last_admin", "Action refusée : ce compte est le dernier administrateur actif de la plateforme.",
            "Action refused: this account is the last active administrator of the platform.");
        Add("admin.email_required", "L'email est requis.", "The email is required.");
        Add("admin.role_invalid", "Rôle invalide.", "Invalid role.");
        Add("admin.role_change_by_action", "Le rôle se change par l'action « Changer le rôle », avec un motif.", "The role is changed with the “Change role” action, with a reason.");
        Add("admin.status_change_by_action", "Le statut se change par les actions « Suspendre » ou « Réactiver », avec un motif.",
            "The status is changed with the “Suspend” or “Reactivate” actions, with a reason.");
        Add("admin.role_unchanged", "Ce compte a déjà ce rôle.", "This account already has this role.");
        Add("admin.own_role", "Vous ne pouvez pas retirer votre propre rôle admin.", "You cannot remove your own admin role.");
        Add("admin.role_updated", "Rôle mis à jour.", "Role updated.");
        Add("admin.own_suspend", "Vous ne pouvez pas suspendre votre propre compte.", "You cannot suspend your own account.");
        Add("admin.already_suspended", "Ce compte est déjà suspendu.", "This account is already suspended.");
        Add("admin.suspended", "Compte suspendu.", "Account suspended.");
        Add("admin.already_active", "Ce compte est déjà actif.", "This account is already active.");
        Add("admin.reactivated", "Compte réactivé.", "Account reactivated.");
        Add("admin.own_delete", "Vous ne pouvez pas supprimer votre propre compte.", "You cannot delete your own account.");
        Add("admin.account_deleted", "Compte supprimé.", "Account deleted.");
        Add("admin.account_deleted_permanently", "Compte supprimé définitivement.", "Account permanently deleted.");
        Add("admin.permanent_delete_failed", "La suppression définitive a échoué.", "The permanent deletion failed.");
        Add("admin.email_marked_verified", "Email marqué comme vérifié.", "Email marked as verified.");
        Add("admin.reset_link_not_sent", "Le lien a été créé mais l'email n'a pas pu être envoyé.", "The link was created but the email could not be sent.");
        Add("admin.reset_link_sent", "Lien de réinitialisation envoyé.", "Reset link sent.");
        Add("admin.sessions_revoked", "Sessions révoquées.", "Sessions revoked.");
        Add("admin.plan_required", "Choisissez le plan à accorder.", "Choose the plan to grant.");
        AddPattern("admin.plan_granted", "Plan {0} accordé jusqu'au {1}.", "Plan {0} granted until {1}.");
        Add("admin.wallet_operation_in_progress", "Une autre opération sur ce portefeuille est en cours. Réessaie dans un instant.",
            "Another operation on this wallet is in progress. Try again in a moment.");

        // Marketing
        Add("marketing.body_required", "Corps requis.", "A body is required.");
        Add("marketing.link_invalid", "Lien invalide.", "Invalid link.");
        Add("marketing.link_must_be_winplus", "Le lien doit pointer vers https://winplus.cm.", "The link must point to https://winplus.cm.");
        AddPattern("marketing.field_format", "{0} : minuscules, chiffres et tirets seulement.", "{0}: lowercase letters, digits and hyphens only.");
    }
}
