namespace Backend.Services.Localization;

public static partial class ApiMessageCatalog
{
    /// <summary>WinAI (assistant, parcours, coach d'examen), révisions, programme, objectifs, historique, favoris.</summary>
    private static void RegisterLearning()
    {
        // WinAI
        Add("ai.unavailable", "Service IA indisponible.", "The AI service is unavailable.", "Service unavailable");
        Add("ai.temporarily_unavailable", "Service IA temporairement indisponible.", "The AI service is temporarily unavailable.");
        Add("ai.not_responding", "Le service IA ne répond pas.", "The AI service is not responding.", "Could not reach AI service");
        Add("ai.maintenance", "WinAI est momentanément indisponible (maintenance en cours). Réessayez dans quelques minutes.",
            "WinAI is temporarily unavailable (maintenance in progress). Try again in a few minutes.");
        AddPattern("ai.feature_not_in_plan", "« {0} » n'est pas inclus dans votre plan. Passez à un plan supérieur pour l'utiliser.",
            "“{0}” is not included in your plan. Upgrade your plan to use it.");
        Add("ai.data_access_denied", "Accès refusé à ces données.", "Access to this data is denied.");
        Add("ai.path_unavailable", "WinAI n'a pas pu calculer de parcours pour le moment (données insuffisantes ou service indisponible).",
            "WinAI could not work out a learning path for now (not enough data, or the service is unavailable).");
        Add("ai.study_plan_unavailable", "WinAI n'a pas pu calculer de plan d'étude pour le moment (données insuffisantes ou service indisponible).",
            "WinAI could not work out a study plan for now (not enough data, or the service is unavailable).");
        Add("ai.user_id_invalid", "Identifiant d'utilisateur invalide.", "Invalid user ID.", "Invalid user ID");
        Add("ai.subject_id_invalid", "Identifiant de contenu invalide.", "Invalid content identifier.", "SubjectId must be > 0");
        Add("ai.feedback_type_invalid", "Type d'avis invalide.", "Invalid feedback type.", "Invalid feedback type");
        Add("ai.feedback_recorded", "Avis enregistré.", "Feedback recorded.", "Feedback recorded");
        Add("ai.memory_type_invalid", "Type de mémoire invalide.", "Invalid memory type.", "Invalid memory type");
        Add("ai.memory_saved", "Mémoire enregistrée.", "Memory saved.", "Memory saved");
        Add("ai.memory_not_found", "Mémoire introuvable.", "Memory not found.");
        Add("ai.message_required", "Le message est vide.", "Message content is required.");
        Add("ai.conversation_not_found", "Conversation introuvable.", "Conversation not found.");
        Add("ai.message_not_found_or_denied", "Message introuvable ou accès refusé.", "Message not found or access denied.");
        Add("ai.rating_invalid", "La note doit valoir -1, 0 ou 1.", "Rating must be -1, 0, or 1.");
        Add("ai.message_error", "Votre message n'a pas pu être traité. Réessayez dans un instant.", "Your message could not be processed. Try again in a moment.",
            "An error occurred while processing your message");
        Add("ai.conversation_create_error", "La conversation n'a pas pu être créée. Réessayez dans un instant.", "The conversation could not be created. Try again in a moment.",
            "An error occurred while creating the conversation");
        Add("ai.conversations_load_error", "Les conversations n'ont pas pu être chargées. Réessayez dans un instant.", "The conversations could not be loaded. Try again in a moment.",
            "An error occurred while retrieving conversations");
        Add("ai.conversation_load_error", "La conversation n'a pas pu être chargée. Réessayez dans un instant.", "The conversation could not be loaded. Try again in a moment.",
            "An error occurred while retrieving the conversation");
        Add("ai.conversation_update_error", "La conversation n'a pas pu être modifiée. Réessayez dans un instant.", "The conversation could not be updated. Try again in a moment.",
            "An error occurred while updating the conversation");
        Add("ai.conversation_delete_error", "La conversation n'a pas pu être supprimée. Réessayez dans un instant.", "The conversation could not be deleted. Try again in a moment.",
            "An error occurred while deleting the conversation");
        Add("ai.feedback_error", "Votre avis n'a pas pu être enregistré. Réessayez dans un instant.", "Your feedback could not be saved. Try again in a moment.",
            "An error occurred while adding feedback");
        Add("ai.context_load_error", "Le contexte n'a pas pu être chargé. Réessayez dans un instant.", "The context could not be loaded. Try again in a moment.",
            "An error occurred while retrieving context");
        Add("ai.context_sync_error", "Le contexte n'a pas pu être synchronisé. Réessayez dans un instant.", "The context could not be synchronised. Try again in a moment.",
            "An error occurred while syncing context");

        // Coach d'examen
        Add("coach.no_active_plan", "Aucun plan de coaching d'examen en cours.", "No active exam coach plan found.");
        Add("coach.plan_not_found", "Plan introuvable.", "Plan not found.");
        AddPattern("coach.day_already_done", "Le jour {0} est déjà marqué comme terminé.", "Day {0} has already been marked as completed.");
        Add("coach.plan_deactivated", "Plan désactivé.", "Plan deactivated successfully.");
        Add("coach.child_not_linked", "Cet enfant n'est pas lié à votre compte.", "This child is not linked to your account.");
        Add("coach.exam_type_and_date_required", "exam_type et exam_date sont requis : aucun plan actif n'existe pour cet enfant.",
            "exam_type and exam_date are required: this child has no active plan.");
        Add("coach.generation_failed", "Le plan n'a pas pu être généré par WinAI.", "AI plan generation failed.");
        Add("coach.exam_type_invalid", "Type d'examen invalide.", "Invalid exam type.");

        // Révisions et notes
        Add("revision.not_found", "Fiche de révision introuvable.", "Revision not found.");
        Add("revision.or_enrollment_not_found", "Fiche de révision ou inscription introuvable.", "Revision or enrollment not found.");
        Add("revision.subject_required", "La matière est requise.", "The subject is required.");
        Add("revision.no_document", "Aucun document pour cette fiche.", "This sheet has no document.");
        Add("revision.document_gone", "Le document de cette fiche n'est plus disponible. Contactez un administrateur.",
            "The document for this sheet is no longer available. Contact an administrator.");
        Add("revision.document_load_error", "Impossible de charger le document pour le moment.", "The document cannot be loaded right now.");
        Add("revision.note_subject_required", "Indiquez le contenu concerné.", "Specify the content concerned.", "subjectId requis.");
        Add("revision.note_empty", "La note est vide.", "The note is empty.");
        Add("revision.note_too_long", "300 caractères maximum.", "300 characters at most.");
        Add("revision.tag_unknown", "Tag inconnu.", "Unknown tag.");

        // Programme scolaire
        Add("curriculum.load_error", "Erreur lors du chargement du programme.", "The curriculum could not be loaded.");
        Add("curriculum.class_unknown", "Classe inconnue.", "Unknown class.");
        Add("curriculum.series_unknown", "Série inconnue.", "Unknown series.");
        Add("curriculum.class_save_error", "Erreur lors de l'enregistrement de la classe.", "The class could not be saved.");
        Add("curriculum.chapter_unknown", "Chapitre inconnu.", "Unknown chapter.");
        Add("curriculum.state_unknown", "État inconnu.", "Unknown state.");
        Add("curriculum.too_many_chapters", "Trop de chapitres enregistrés.", "Too many chapters saved.");
        Add("curriculum.chapter_save_error", "Erreur lors de l'enregistrement du chapitre.", "The chapter could not be saved.");
        Add("curriculum.student_load_error", "Erreur lors du chargement du programme de l'élève.", "The student's curriculum could not be loaded.");
        Add("curriculum.class_load_error", "Erreur lors du chargement de la classe.", "The class could not be loaded.");
        Add("curriculum.institution_load_error", "Erreur lors du chargement de l'établissement.", "The school could not be loaded.");

        // Objectifs
        Add("goal.title_required", "Le titre est requis.", "The title is required.");
        Add("goal.deadline_required", "L'échéance est requise.", "The deadline is required.");
        Add("goal.already_handled", "Cet objectif a déjà été traité.", "This goal has already been handled.");
        Add("goal.target_required", "Renseignez au moins une cible.", "Enter at least one target.");
        Add("goal.target_range", "Chaque cible doit être comprise entre 0 et 200.", "Each target must be between 0 and 200.");
        Add("goal.average_range", "La moyenne doit être comprise entre 0 et 20.", "The average must be between 0 and 20.");
        Add("goal.school_year_required", "Année scolaire requise (ex: 2025-2026).", "The school year is required (e.g. 2025-2026).");

        // Historique
        Add("history.add_error", "Erreur lors de l'ajout à l'historique.", "The event could not be added to the history.");
        Add("history.event_type_required", "Type d'événement requis.", "The event type is required.");
        Add("history.course_id_invalid", "ID de cours invalide.", "Invalid course ID.");
        Add("history.dates_invalid", "Dates invalides.", "Invalid dates.");
        Add("history.dates_order", "La date de début doit être antérieure à la date de fin.", "The start date must be before the end date.");
        Add("history.event_not_found", "Événement non trouvé.", "Event not found.");
        Add("history.event_deleted", "Événement supprimé avec succès.", "Event deleted.");
        Add("history.cleared", "Historique effacé avec succès.", "History cleared.");

        // Favoris et collections
        Add("favorite.course_not_found", "Cours introuvable.", "Course not found.");
        Add("favorite.updated", "Favori mis à jour.", "Favorite updated successfully.");
        Add("favorite.collection_created", "Collection créée.", "Collection created successfully.");
        Add("favorite.collection_updated", "Collection mise à jour.", "Collection updated successfully.");
        Add("favorite.collection_not_found", "Collection introuvable.", "Collection not found.");
        Add("favorite.collection_deleted", "Collection supprimée.", "Collection deleted successfully.");
        Add("favorite.collection_add_failed", "Le favori n'a pas pu être ajouté à la collection.", "Failed to add favorite to collection.");
        Add("favorite.collection_added", "Favori ajouté à la collection.", "Favorite added to collection successfully.");
        Add("favorite.collection_remove_failed", "Le favori n'a pas pu être retiré de la collection.", "Failed to remove favorite from collection.");
        Add("favorite.collection_removed", "Favori retiré de la collection.", "Favorite removed from collection successfully.");
        Add("favorite.collections_reorder_failed", "Les collections n'ont pas pu être réordonnées.", "Failed to reorder collections.");
        Add("favorite.collections_reordered", "Collections réordonnées.", "Collections reordered successfully.");

        // Avis et témoignages sur les contenus
        Add("coursereview.created", "Avis publié.", "Review created successfully.");
        Add("coursereview.updated", "Avis mis à jour.", "Review updated successfully.");
        Add("coursereview.deleted", "Avis supprimé.", "Review deleted successfully.");
        Add("coursereview.marked_helpful", "Avis marqué comme utile.", "Review marked as helpful.");
        Add("coursereview.not_authenticated", "Non authentifié.", "Not authenticated.");
        Add("coursereview.comment_required", "Le commentaire est requis.", "The comment is required.");
        Add("coursereview.rating_invalid", "Note invalide (1-5).", "Invalid rating (1-5).");

        // Épreuves et documents
        Add("subject.not_found", "Contenu introuvable.", "Subject not found.");
        Add("subject.file_url_required", "L'adresse du fichier est requise.", "The file address is required.", "file_url requis");
        Add("subject.edit_own_only", "Vous ne pouvez modifier que vos propres contenus.", "You can only edit your own content.");
        Add("subject.delete_own_only", "Vous ne pouvez supprimer que vos propres contenus.", "You can only delete your own content.");
        Add("subject.document_not_found", "Document introuvable.", "Document not found.");
        Add("subject.login_required", "Veuillez vous connecter pour accéder à ce document.", "Please log in to open this document.");
        Add("subject.answer_key_not_ready", "Le corrigé n'est pas encore disponible pour cette épreuve.", "The answer key is not available yet for this exam paper.");
        Add("subject.file_not_ready", "Le fichier n'est pas encore disponible pour ce contenu.", "The file is not available yet for this content.");
        Add("subject.file_missing", "Ce document n'est pas disponible pour le moment.", "This document is not available at the moment.");
        Add("subject.too_short_for_preview", "Ce document est trop court pour un aperçu. Achetez-le ou abonnez-vous pour le lire.",
            "This document is too short for a preview. Buy it or subscribe to read it.");
        Add("subject.download_closed", "Le téléchargement des épreuves, corrigés et livres n'est plus disponible. Ouvrez le document dans la visionneuse de l'application.",
            "Downloading exam papers, answer keys and books is no longer available. Open the document in the app viewer.");
        Add("subject.category_not_found", "Catégorie non trouvée.", "Category not found.");
        Add("subject.folder_not_found", "Dossier introuvable.", "Folder not found.");
        Add("subject.id_invalid", "Identifiant invalide.", "Invalid identifier.");
        Add("subject.download_not_found", "Téléchargement introuvable.", "Download not found.");
        Add("subject.audience_invalid", "Public invalide (student, parent ou teacher).", "Invalid audience (student, parent or teacher).");
        Add("subject.content_type_unknown", "Type de contenu inconnu.", "Unknown content type.");
        Add("subject.english_text_too_long", "Texte anglais trop long (20 000 caractères au plus).", "The English text is too long (20,000 characters at most).");
        Add("subject.translation_unavailable", "La traduction automatique est indisponible pour le moment. Le contenu reste affiché en français ; réessayez plus tard.",
            "Automatic translation is unavailable right now. The content stays in French; try again later.");
    }

    /// <summary>Compte, messagerie, groupes, forum, parent, établissement.</summary>
    private static void RegisterCommunity()
    {
        // Compte
        Add("account.username_format", "Le nom d'utilisateur doit faire 3 à 32 caractères (lettres, chiffres, point, - ou _).",
            "The username must be 3 to 32 characters long (letters, digits, dot, - or _).");
        Add("account.username_taken", "Ce nom d'utilisateur est déjà pris.", "This username is already taken.");
        Add("account.avatar_invalid", "Image invalide. Formats acceptés : JPG, PNG, GIF, WEBP. Taille maximale : 5 Mo.",
            "Invalid image file. Allowed: JPG, PNG, GIF, WEBP. Max size: 5MB.", "Invalid image file. Allowed: JPG, PNG, GIF, WEBP. Max size: 5MB");
        Add("account.cover_invalid", "Image invalide. Formats acceptés : JPG, PNG, GIF, WEBP. Taille maximale : 8 Mo.",
            "Invalid image file. Allowed: JPG, PNG, GIF, WEBP. Max size: 8MB.", "Invalid image file. Allowed: JPG, PNG, GIF, WEBP. Max size: 8MB");
        Add("account.no_file", "Aucun fichier fourni.", "No file provided.");
        Add("account.no_avatar", "Aucune photo de profil à supprimer.", "No avatar to delete.");
        Add("account.avatar_deleted", "Photo de profil supprimée.", "Avatar deleted successfully.");
        Add("account.no_cover", "Aucune image de couverture à supprimer.", "No cover to delete.");
        Add("account.cover_deleted", "Image de couverture supprimée.", "Cover deleted.");
        Add("account.deleted", "Votre compte a été supprimé.", "Your account has been deleted.");
        Add("account.delete_failed", "La suppression du compte a échoué. Réessayez plus tard.", "The account could not be deleted. Try again later.");
        Add("account.password_needed_for_email", "Saisissez votre mot de passe actuel pour changer d'adresse e-mail.",
            "Enter your current password to change your email address.");
        Add("account.password_incorrect", "Mot de passe incorrect.", "Incorrect password.");
        Add("account.email_in_use", "Cette adresse e-mail est déjà utilisée.", "This email address is already in use.", "Email already in use", "Cet email est déjà utilisé");
        Add("account.email_code_sent", "Code de vérification envoyé à la nouvelle adresse.", "Verification code sent to the new email address.", "Verification code sent to new email");
        Add("account.no_pending_email_change", "Aucun changement d'adresse en attente.", "No pending email change.");
        Add("account.email_code_expired", "Code de vérification expiré.", "Verification code expired.");
        Add("account.email_changed", "Adresse e-mail modifiée.", "Email changed successfully.");
        Add("account.export_no_child_link", "Aucun lien parent-enfant accepté avec ce compte : export refusé.",
            "No accepted parent-child link with this account: export refused.");
        Add("account.session_terminated", "Session fermée.", "Session terminated successfully.");
        Add("account.2fa_enabled", "Double authentification activée. Conservez vos codes de secours en lieu sûr : ils ne seront plus affichés.",
            "Two-factor authentication enabled. Keep your backup codes in a safe place: they will not be shown again.");
        Add("account.2fa_disabled", "Double authentification désactivée.", "Two-factor authentication disabled.");
        Add("account.saved_payment_methods_later", "La sauvegarde de méthodes de paiement sera disponible dans une prochaine version.",
            "Saving payment methods will be available in a later version.");
        Add("account.notification_not_found", "Notification introuvable.", "Notification not found.");
        Add("account.contact_form_invalid", "Vérifiez les champs du formulaire.", "Check the form fields.");

        // Messagerie
        Add("message.self", "Impossible de se contacter soi-même.", "You cannot message yourself.");
        Add("message.contacts_only", "Vous ne pouvez envoyer un message qu'à vos contacts liés.", "You can only message your linked contacts.");
        Add("message.too_many_new_conversations", "Trop de nouvelles conversations aujourd'hui. Attendez qu'on vous réponde ou réessayez demain.",
            "Too many new conversations today. Wait for a reply or try again tomorrow.");
        Add("message.attachment_type_invalid", "Type de pièce jointe invalide (image, pdf, voice ou video).", "Invalid attachment type (image, pdf, voice or video).");
        AddPattern("message.file_too_large", "Fichier trop volumineux (max {0} Mo).", "The file is too large ({0} MB at most).");
        // Copie de devoir téléversée (07/12/2026).
        AddPattern("submission.file_type", "Type de fichier non accepté ({0}).", "File type not accepted ({0}).");
        Add("submission.pick_student", "Choisis l'élève.", "Choose the student.");
        Add("submission.storage_unavailable", "Stockage indisponible.", "File storage is unavailable.");
        Add("submission.upload_failed", "Envoi du fichier impossible, réessaie.", "The file could not be sent, please try again.");
        // Moyennes, rang et bulletin du mode École (08/12/2026, lot 4 étapes 13c/d/e).
        Add("reportcard.no_active_year", "Aucune année scolaire active : créez-en une d'abord.", "No active school year: create one first.");
        Add("reportcard.period_not_found", "Période introuvable.", "Period not found.");
        Add("reportcard.no_students", "Aucun élève dans cette classe.", "There are no students in this class.");
        Add("reportcard.student_not_in_class", "Élève introuvable dans cette classe.", "Student not found in this class.");
        Add("reportcard.no_grades", "Aucune note saisie pour cette période.", "No grades entered for this period.");
        Add("reportcard.not_published", "Résultats non publiés.", "Results not published.");
        // Rôles des enseignants dans une classe (08/12/2026, lot 4 étape 15b).
        Add("classroles.invalid_request", "Requête invalide.", "Invalid request.");
        Add("classroles.teacher_not_in_class", "Cet enseignant n'est pas affecté à cette classe.", "This teacher is not assigned to this class.");
        Add("classroles.subject_not_in_class", "Une matière saisie n'appartient pas à la classe.", "A subject entered does not belong to the class.");
        Add("classroles.own_subjects_only", "Vous ne pouvez saisir que les notes de vos matières.", "You can only enter grades for your own subjects.");
        AddPattern("message.extension_not_allowed_for_type", "Extension non autorisée pour ce type ({0}).", "This extension is not allowed for this type ({0}).");
        Add("message.inappropriate", "Votre message contient un contenu inapproprié et n'a pas pu être envoyé.",
            "Your message contains inappropriate content and could not be sent.");
        Add("message.quoted_not_found", "Message cité introuvable dans cette conversation.", "The quoted message was not found in this conversation.");
        Add("message.not_found", "Message introuvable.", "Message not found.");
        Add("message.cancel_own_scheduled_only", "Tu ne peux annuler que tes propres messages programmés.", "You can only cancel your own scheduled messages.");
        Add("message.no_longer_scheduled", "Ce message n'est plus programmé : il a déjà été envoyé.", "This message is no longer scheduled: it has already been sent.",
            "Ce message n'est plus programmé  il a déjà été envoyé.", "Ce message n'est plus programmé — il a déjà été envoyé.");
        Add("message.delete_own_only", "Tu ne peux supprimer que tes propres messages.", "You can only delete your own messages.");
        Add("message.no_access", "Tu n'as pas accès à ce message.", "You do not have access to this message.");
        Add("message.templates_limit", "Limite de 20 modèles atteinte. Supprime-en un pour en ajouter un nouveau.",
            "You have reached the limit of 20 templates. Delete one to add a new one.");
        Add("message.template_name_text_required", "Nom et texte requis.", "Name and text are required.");

        // Groupes de discussion et groupes d'étude
        Add("group.name_required", "Le nom du groupe est requis.", "The group name is required.");
        Add("group.admins_add_members_only", "Seuls les administrateurs du groupe peuvent ajouter des membres.", "Only group administrators can add members.");
        Add("group.no_member_to_add", "Aucun membre à ajouter.", "No member to add.");
        Add("group.not_member", "Tu ne fais pas partie de ce groupe.", "You are not part of this group.");
        AddVariant("group.not_member", "Vous n'êtes pas membre de ce groupe.", "You are not a member of this group.");
        Add("group.announcement_channel", "Ce groupe est un canal d'annonce : seuls les administrateurs peuvent y écrire.",
            "This group is an announcement channel: only administrators can post in it.");
        Add("group.message_empty", "Message vide : ajoute du texte ou une pièce jointe.", "Empty message: add some text or an attachment.");
        Add("group.admin_pin_only", "Seul un administrateur du groupe peut épingler un message.", "Only a group administrator can pin a message.");
        Add("group.admin_setting_only", "Seul un administrateur du groupe peut changer ce paramètre.", "Only a group administrator can change this setting.");
        Add("group.name_length", "Le nom doit contenir entre 3 et 80 caractères.", "The name must be between 3 and 80 characters long.");
        Add("group.subject_too_long", "La matière ne peut pas dépasser 100 caractères.", "The subject cannot exceed 100 characters.");
        Add("group.description_too_long", "La description ne peut pas dépasser 500 caractères.", "The description cannot exceed 500 characters.");
        Add("group.forbidden_character", "Le texte contient un caractère non autorisé.", "The text contains a character that is not allowed.");
        AddPattern("group.plan_max_owned", "Votre plan permet de créer {0} groupe(s) d'étude. Passez à un plan supérieur pour en créer davantage.",
            "Your plan lets you create {0} study group(s). Upgrade your plan to create more.");
        Add("group.invite_code_invalid", "Code d'invitation invalide.", "Invalid invitation code.");
        Add("group.invite_code_no_match", "Aucun groupe ne correspond à ce code.", "No group matches this code.");
        Add("group.already_member", "Déjà membre du groupe.", "Already a member of the group.");
        Add("group.member_not_found", "Membre introuvable.", "Member not found.");

        // Visio (ajouts du 30/11)
        Add("visio.session_not_recordable", "Cette séance ne peut pas être enregistrée.", "This session cannot be recorded.");
        AddPattern("visio.room_opens_minutes_before", "La salle ouvre {0} minutes avant le début de la séance.", "The room opens {0} minutes before the session starts.");

        // Forum et annonces
        Add("forum.posting_disabled", "La publication sur le forum est momentanément désactivée.", "Posting on the forum is temporarily disabled.");
        Add("forum.thread_not_found", "Discussion introuvable.", "Thread not found.");
        Add("forum.post_not_found", "Message du forum introuvable.", "Post not found.");
        Add("announcement.not_found", "Annonce introuvable.", "Announcement not found.");
        Add("announcement.deleted", "Annonce supprimée.", "Announcement deleted.");
        Add("announcement.published", "Annonce publiée.", "Announcement published.");
        Add("announcement.expiry_past", "La date d'expiration est déjà passée : l'annonce ne serait vue par personne.",
            "The expiry date has already passed: nobody would see the announcement.");

        // Parent
        Add("parent.child_not_linked", "Accès refusé : cet enfant n'est pas lié à votre compte.", "Access denied: this child is not linked to your account.");
        Add("parent.not_found", "Parent introuvable.", "Parent not found.");
        Add("parent.settings_updated", "Réglages enregistrés.", "Settings updated.");
        Add("parent.no_student_with_email", "Aucun élève trouvé avec cet email.", "No student found with this email.");
        Add("parent.not_a_student_account", "Ce compte n'est pas un compte élève : votre enfant doit avoir son propre compte élève.",
            "This is not a student account: your child needs their own student account.");
        Add("parent.child_already_linked", "Cet enfant est déjà lié à votre compte.", "This child is already linked to your account.");
        Add("parent.request_pending", "Demande déjà envoyée, en attente de réponse de l'élève.", "Request already sent, waiting for the student's answer.");
        Add("parent.link_not_found", "Lien non trouvé.", "Link not found.");
        Add("parent.alert_service_unavailable", "Le service d'alertes WinAI est indisponible.", "AI alert service unavailable.");
        AddPattern("parent.purchase_duplicate", "Cet achat a déjà été enregistré (commande {0}). Aucun second débit n'a été effectué.",
            "This purchase has already been recorded (order {0}). No second debit was made.");
        Add("parent.child_already_owns", "Votre enfant a déjà accès à cette épreuve.", "Your child already has access to this exam paper.");
        Add("parent.balance_insufficient_recharge", "Solde du portefeuille insuffisant pour cet achat. Rechargez via Mobile Money pour continuer.",
            "Your wallet balance is too low for this purchase. Top up with Mobile Money to continue.");
        Add("parent.purchase_in_progress", "Un autre achat sur votre portefeuille est en cours de traitement. Réessayez dans un instant.",
            "Another purchase on your wallet is being processed. Try again in a moment.");
        Add("parent.balance_insufficient", "Solde du portefeuille insuffisant pour cet achat.", "Your wallet balance is too low for this purchase.");
        Add("parent.album_unreadable", "Album illisible.", "The album cannot be read.");
        Add("parent.report_empty", "Le contenu du rapport est vide.", "The report is empty.");
        Add("parent.not_teaching_student", "Vous n'enseignez pas à cet élève.", "You do not teach this student.");
        Add("parent.no_parent_linked", "Aucun parent lié à cet élève.", "No parent is linked to this student.");
        Add("parent.plan_no_more_children", "Le plan de ce parent ne couvre plus d'enfant supplémentaire. Il doit passer à un plan supérieur avant que tu acceptes.",
            "This parent's plan does not cover another child. They must upgrade their plan before you accept.");
        Add("parent.attachment_not_found", "Rattachement introuvable.", "Link request not found.");

        // Rendez-vous parents et professeurs
        Add("meeting.slot_count_range", "Entre 1 et 24 créneaux à la fois.", "Between 1 and 24 time slots at a time.");
        Add("meeting.duration_range", "Durée entre 5 et 120 minutes.", "Duration between 5 and 120 minutes.");
        Add("meeting.mode_invalid", "Mode invalide.", "Invalid mode.");
        Add("meeting.first_slot_future", "Le premier créneau doit être dans le futur.", "The first time slot must be in the future.");
        Add("meeting.slots_overlap", "Ces créneaux chevauchent des créneaux déjà publiés.", "These time slots overlap slots that are already published.");
        Add("meeting.teacher_not_found", "Enseignant introuvable.", "Teacher not found.");
        Add("meeting.slot_unavailable", "Ce créneau n'est plus disponible.", "This time slot is no longer available.");
        Add("meeting.teacher_not_of_child", "Cet enseignant n'enseigne pas à cet enfant.", "This teacher does not teach this child.");
        Add("meeting.slot_just_taken", "Ce créneau vient d'être réservé. Choisissez-en un autre.", "This time slot has just been booked. Choose another one.");
        Add("meeting.not_found", "Rendez-vous introuvable.", "Appointment not found.");

        // Établissement
        Add("institution.account_not_attached", "Compte non rattaché à un établissement.", "This account is not attached to a school.");
        AddVariant("institution.account_not_attached", "Compte institution non rattaché à un établissement.", "This account is not attached to a school.");
        AddVariant("institution.account_not_attached", "Compte institution non rattaché.", "This account is not attached to a school.");
        Add("institution.accounts_only", "Réservé aux comptes d'établissement.", "School accounts only.");
        Add("institution.not_found", "Établissement introuvable.", "School not found.", "Institution not found", "Institution introuvable.");
        Add("institution.access_denied", "Accès refusé à cette institution.", "Access to this school is denied.");
        Add("institution.id_required", "Indiquez l'établissement.", "Specify the school.", "InstitutionId requis.");
        Add("institution.teacher_id_required", "Indiquez le professeur.", "Specify the teacher.", "TeacherId requis.");
        Add("institution.student_id_required", "Indiquez l'élève pour un rapport individuel.", "Specify the student for an individual report.", "studentId requis pour un rapport individuel.");
        Add("institution.teacher_not_found", "Professeur introuvable.", "Teacher not found.");
        Add("institution.affiliation_active", "Affiliation déjà active.", "This affiliation is already active.");
        Add("institution.request_already_sent", "Demande déjà envoyée.", "Request already sent.");
        Add("institution.own_request", "Vous ne pouvez pas accepter votre propre demande.", "You cannot accept your own request.");
        Add("institution.teacher_not_affiliated", "Ce professeur n'est pas affilié à votre établissement.", "This teacher is not affiliated with your school.");
        AddVariant("institution.teacher_not_affiliated", "Cet enseignant n'est pas affilié à votre établissement.", "This teacher is not affiliated with your school.");
        Add("institution.student_not_confirmed", "Cet élève n'a pas confirmé son rattachement à votre établissement.", "This student has not confirmed that they belong to your school.");
        Add("institution.student_refused_teacher", "Cet élève a refusé ce professeur : le lien ne peut pas être imposé.", "This student declined this teacher: the link cannot be forced.");
        Add("institution.you_not_affiliated", "Vous n'êtes pas affilié à cette institution.", "You are not affiliated with this school.");
        Add("institution.student_not_member", "Cet élève n'appartient pas à cette institution.", "This student does not belong to this school.");
        AddVariant("institution.student_not_member", "Élève non rattaché à cette institution.", "This student does not belong to this school.");
        Add("institution.already_in_contact", "Déjà en contact avec cet élève.", "You are already in contact with this student.");
        Add("institution.request_already_handled", "Cette demande a déjà été traitée.", "This request has already been handled.");
        Add("institution.student_not_found_here", "Élève introuvable dans votre établissement.", "Student not found in your school.");
        Add("institution.student_not_found", "Élève introuvable.", "Student not found.");
        Add("institution.no_student_with_address", "Aucun élève de votre établissement avec cette adresse. Importez-le d'abord dans l'annuaire.",
            "No student in your school has this address. Import them into the directory first.");
        Add("institution.no_students_yet", "Aucun élève n'est encore rattaché à votre établissement : WinAI ne peut pas proposer de plan.",
            "No student is attached to your school yet: WinAI cannot suggest a plan.");
        Add("institution.file_empty", "Fichier vide.", "The file is empty.");
        Add("institution.import_max_rows", "5 000 lignes maximum par import.", "5,000 rows at most per import.");
        Add("institution.email_missing_or_invalid", "Email absent ou invalide.", "Email missing or invalid.");
        Add("institution.already_class_teacher", "Déjà enseignant de cette classe.", "Already a teacher of this class.");
        Add("institution.assignment_not_found", "Affectation introuvable.", "Assignment not found.");
        Add("institution.type_invalid", "Type d'établissement invalide.", "Invalid school type.");
        Add("institution.cycle_required", "Choisissez au moins un cycle.", "Choose at least one cycle.");
        Add("institution.name_required", "Indiquez le nom de votre établissement.", "Enter the name of your school.");
        Add("institution.mode_invalid", "Mode d'établissement invalide.", "Invalid organisation mode.");
        Add("institution.type_mode_mismatch", "Ce type d'établissement ne correspond pas au mode choisi.", "This type does not match the chosen mode.");
        Add("institution.city_required", "Indiquez la ville de votre établissement.", "Enter the city of your organisation.");
        Add("institution.child_not_found", "Enfant introuvable.", "Child not found.");
        Add("institution.region_invalid", "Choisissez une des dix régions du Cameroun.", "Choose one of the ten regions of Cameroon.");

        // Établissement : annonces, bulletins, devoirs, examens blancs, licence, rapports
        Add("institution.announcement_fields_required", "Titre et message sont obligatoires.", "Title and message are required.");
        AddPattern("institution.announcement_title_max", "Titre limité à {0} caractères.", "The title is limited to {0} characters.");
        AddPattern("institution.announcement_message_max", "Message limité à {0} caractères.", "The message is limited to {0} characters.");
        Add("institution.recipients_invalid", "Destinataires invalides.", "Invalid recipients.");
        Add("institution.end_date_future", "La date de fin doit être dans le futur.", "The end date must be in the future.");
        Add("institution.period_invalid_max", "Période invalide (400 jours au plus).", "Invalid period (400 days at most).");
        Add("institution.period_invalid", "Période invalide.", "Invalid period.");
        Add("institution.period_name_required", "Donnez un nom à la période (ex. 1er trimestre).", "Give the period a name (e.g. 1st term).");
        Add("institution.bulletin_not_found", "Bulletin introuvable.", "Report card not found.");
        Add("institution.homework_choose_quiz", "Choisissez un quiz ou une épreuve.", "Choose a quiz or an exam paper.");
        Add("institution.deadline_future", "La date limite doit être dans le futur.", "The deadline must be in the future.");
        Add("institution.mock_class_required", "Choisissez au moins une classe.", "Choose at least one class.");
        Add("institution.mock_close_after_open", "La fermeture doit suivre l'ouverture.", "The closing time must be after the opening time.");
        Add("institution.mock_close_future", "La fermeture doit être dans le futur.", "The closing time must be in the future.");
        Add("institution.mock_duration_range", "Durée entre 5 minutes et 8 heures.", "Duration between 5 minutes and 8 hours.");
        Add("institution.mock_not_found", "Examen blanc introuvable.", "Mock exam not found.");
        Add("institution.mock_results_published", "Résultats déjà publiés.", "Results already published.");
        AddPattern("institution.license_trial_open", "Licence d'essai ouverte jusqu'au {0} ({1} sièges).", "Trial licence open until {0} ({1} seats).");
        AddPattern("institution.license_active_until", "Licence active jusqu'au {0}.", "Licence active until {0}.");
        Add("institution.no_paid_license", "Aucune licence payée en cours.", "No paid licence in progress.");
        Add("institution.license_not_found", "Licence introuvable.", "Licence not found.");
        Add("institution.winai_needs_license", "Les analyses WinAI de l'établissement sont incluses dans la licence WinPlus. Souscrivez une licence (ou un essai) pour les utiliser.",
            "WinAI analyses for the school are included in the WinPlus licence. Take out a licence (or a trial) to use them.");
        Add("institution.winai_in_license", "Les analyses WinAI de l'établissement sont incluses dans la licence WinPlus.",
            "WinAI analyses for the school are included in the WinPlus licence.");
        Add("institution.winai_budget_spent", "Le budget WinAI de votre licence est épuisé pour cette période.", "The WinAI budget of your licence is used up for this period.");
        Add("institution.action_plan_unavailable", "Plan d'action WinAI indisponible pour le moment.", "The WinAI action plan is unavailable right now.");
        Add("institution.no_email_on_account", "Aucune adresse e-mail sur ce compte.", "This account has no email address.");
        Add("institution.report_not_sent", "Le rapport n'a pas pu être envoyé. Réessayez dans un instant.", "The report could not be sent. Try again in a moment.");
    }
}
