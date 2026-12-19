namespace Backend.Services.Localization;

public static partial class ApiMessageCatalog
{
    /// <summary>Tutorat : profil, tarifs, réservations, engagements mensuels, avis, signalements, vérification, visio.</summary>
    private static void RegisterTutoring()
    {
        // ── Profil et documents du répétiteur ────────────────────────────────
        Add("tutor.not_found", "Ce tuteur n'existe pas.", "This tutor does not exist.");
        Add("tutor.not_active", "Ce tuteur n'est pas actif pour l'instant.", "This tutor is not active at the moment.");
        Add("tutor.not_found_or_inactive", "Tuteur introuvable ou non actif.", "Tutor not found or not active.");
        Add("tutor.profile_not_found", "Profil tuteur introuvable.", "Tutor profile not found.");
        Add("tutor.profile_not_found_or_inactive", "Profil tuteur introuvable ou non actif.", "Tutor profile not found or not active.");
        Add("tutor.profile_teacher_only", "Seul un compte Professeur peut activer le Mode Tuteur.", "Only a Teacher account can turn on Tutor Mode.");
        Add("tutor.profile_activate_first", "Active d'abord ton profil de tuteur.", "Activate your tutor profile first.");
        Add("tutor.file_missing", "Fichier manquant.", "File missing.");
        Add("tutor.file_too_large_10", "Fichier trop volumineux (10 Mo maximum).", "File too large (10 MB maximum).");
        Add("tutor.video_format", "Format non supporté (MP4, WEBM ou MOV).", "Unsupported format (MP4, WEBM or MOV).");
        Add("tutor.document_format", "Format non supporté (PDF, JPG, PNG ou WEBP).", "Unsupported format (PDF, JPG, PNG or WEBP).");
        Add("tutor.video_too_large", "Vidéo trop volumineuse (25 Mo au maximum, environ 1 minute en bonne qualité).", "Video too large (25 MB maximum, about 1 minute in good quality).");
        Add("tutor.upload_unavailable", "Téléversement impossible pour l'instant.", "Upload is unavailable right now.");
        Add("tutor.document_url_required", "URL du document requise.", "The document URL is required.");
        Add("tutor.document_source", "Le document doit être envoyé depuis l'écran de dépôt (lien https du stockage WinPlus).", "The document must be sent from the upload screen (https link to WinPlus storage).");
        Add("tutor.document_link_invalid", "Le lien du document est invalide (trop long).", "The document link is invalid (too long).");
        AddPattern("tutor.monthly_discount_range", "La remise mensuelle est comprise entre 0 % et {0} %.", "The monthly discount must be between 0% and {0}%.");
        Add("tutor.winai_no_answer", "WinAI n'a pas pu répondre. Réessayez dans un instant.", "WinAI could not answer. Try again in a moment.");
        Add("tutor.winai_unavailable", "WinAI est momentanément indisponible. Réessaie dans un instant.", "WinAI is temporarily unavailable. Try again in a moment.");

        // ── Tarifs ───────────────────────────────────────────────────────────
        Add("tutor.pricing.not_set", "Ce tuteur n'a pas encore fixé son tarif.", "This tutor has not set a rate yet.");
        Add("tutor.pricing.no_group", "Ce tuteur ne propose pas de séances de groupe.", "This tutor does not offer group sessions.");
        AddPattern("tutor.pricing.group_max", "Ce tuteur accepte au plus {0} élèves par séance.", "This tutor accepts at most {0} students per session.");
        Add("tutor.pricing.base_positive", "Chaque tarif de base doit être un montant positif en XAF.", "Each base rate must be a positive amount in XAF.");
        Add("tutor.pricing.duration_tiers_duplicate", "Deux paliers de dégressivité ne peuvent pas commencer à la même durée.", "Two duration tiers cannot start at the same length.");
        Add("tutor.pricing.group_tiers_duplicate", "Deux paliers de groupe ne peuvent pas commencer à la même taille.", "Two group tiers cannot start at the same size.");
        AddPattern("tutor.pricing.max_duration_tiers", "La grille ne peut pas dépasser {0} paliers de dégressivité.", "The price list cannot have more than {0} duration tiers.");
        AddPattern("tutor.pricing.max_modifiers", "La grille ne peut pas dépasser {0} modulations par créneau.", "The price list cannot have more than {0} time-slot adjustments.");
        AddPattern("tutor.pricing.max_rates", "La grille ne peut pas dépasser {0} tarifs de base.", "The price list cannot have more than {0} base rates.");
        AddPattern("tutor.pricing.duration_discount_range", "La remise d'un palier de dégressivité est comprise entre 1 % et {0} %.", "A duration tier discount must be between 1% and {0}%.");
        AddPattern("tutor.pricing.group_discount_range", "La remise par élève d'un palier est comprise entre 1 % et {0} %.", "A tier's per-student discount must be between 1% and {0}%.");
        AddPattern("tutor.pricing.group_size_range", "La taille maximale d'un groupe est comprise entre 2 et {0} élèves.", "The maximum group size must be between 2 and {0} students.");
        AddPattern("tutor.pricing.max_group_tiers", "Le prix de groupe ne peut pas dépasser {0} paliers.", "Group pricing cannot have more than {0} tiers.");
        AddPattern("tutor.pricing.group_flat_range", "Le prix fixe du groupe se règle entre {0} % et {1} % du prix individuel.", "The fixed group price must be between {0}% and {1}% of the individual price.");
        Add("tutor.pricing.mode_invalid", "Mode de tarif invalide (en ligne ou présentiel).", "Invalid rate mode (online or in person).");
        Add("tutor.pricing.group_method_invalid", "Méthode de prix de groupe invalide (prix par élève dégressif ou prix fixe).", "Invalid group pricing method (decreasing price per student or fixed price).");
        Add("tutor.pricing.duration_tier_start", "Un palier de dégressivité commence à une durée multiple de 30 min, entre 1 h et 12 h.", "A duration tier starts at a multiple of 30 min, between 1 h and 12 h.");
        AddPattern("tutor.pricing.group_tier_start", "Un palier de groupe commence entre 2 élèves et la taille maximale ({0}).", "A group tier starts between 2 students and the maximum size ({0}).");
        Add("tutor.pricing.at_least_one_student", "Une séance compte au moins un élève.", "A session has at least one student.");
        AddPattern("tutor.pricing.modifier_scope", "« {0} » : choisis des jours ou une plage horaire, sinon la modulation s'applique à toutes les séances.", "“{0}”: choose days or a time range, otherwise the adjustment applies to every session.");
        AddPattern("tutor.pricing.modifier_time_invalid", "« {0} » : heure invalide ({1}).", "“{0}”: invalid time ({1}).");
        AddPattern("tutor.pricing.modifier_both_times", "« {0} » : indique l'heure de début et l'heure de fin, ou aucune des deux (toute la journée).", "“{0}”: enter both the start and end time, or neither (all day).");
        AddPattern("tutor.pricing.modifier_day_invalid", "« {0} » : jour de la semaine invalide.", "“{0}”: invalid day of the week.");
        AddPattern("tutor.pricing.modifier_end_after_start", "« {0} » : l'heure de fin doit être après l'heure de début (pas de fenêtre à cheval sur minuit).", "“{0}”: the end time must be after the start time (no window across midnight).");
        AddPattern("tutor.pricing.modifier_range", "« {0} » : la modulation doit être comprise entre {1} % et +{2} % (et non nulle).", "“{0}”: the adjustment must be between {1}% and +{2}% (and not zero).");
        AddPattern("tutor.pricing.modifier_half_hours", "« {0} » : les heures se règlent par tranches de 30 min (ex. 18:00 ou 18:30).", "“{0}”: times are set in 30-minute steps (e.g. 18:00 or 18:30).");
        Add("tutor.policy.thresholds", "Le seuil sans remboursement ne peut pas dépasser le seuil de remboursement intégral.", "The no-refund threshold cannot exceed the full-refund threshold.");

        // ── Réservation d'une séance ─────────────────────────────────────────
        Add("booking.not_found", "Réservation introuvable.", "Booking not found.");
        Add("booking.not_yours", "Cette réservation ne t'appartient pas.", "This booking is not yours.");
        Add("booking.no_access", "Tu n'as pas accès à cette réservation.", "You do not have access to this booking.");
        Add("booking.slot_unavailable", "Ce créneau ne correspond à aucune disponibilité déclarée par le tuteur.", "This slot does not match any availability declared by the tutor.");
        Add("booking.slot_taken", "Ce créneau vient d'être réservé par un autre élève.", "This slot has just been booked by another student.");
        Add("booking.weekly_limit", "Ce tuteur a atteint son nombre maximum de séances pour cette semaine. Choisis une autre semaine.", "This tutor has reached the maximum number of sessions for this week. Choose another week.");
        Add("booking.tutor_on_holiday", "Ce tuteur a suspendu ses réservations (vacances).", "This tutor has paused bookings (holidays).");
        AddPattern("booking.notice_hours", "Ce tuteur demande un préavis minimum de {0} heures.", "This tutor requires at least {0} hours' notice.");
        Add("booking.subject_not_taught", "Ce tuteur n'enseigne pas cette matière.", "This tutor does not teach this subject.");
        Add("booking.request_not_pending", "Cette demande n'est plus en attente.", "This request is no longer pending.");
        Add("booking.not_in_dispute", "Cette réservation n'est pas en litige.", "This booking is not in dispute.");
        Add("booking.monthly_session_started", "Cette séance du mois a déjà commencé : elle reste due (conteste-la après coup si elle n'a pas eu lieu).", "This month's session has already started: it remains due (dispute it afterwards if it did not take place).");
        Add("booking.part_of_engagement", "Cette séance fait partie d'un engagement mensuel : accepte ou refuse l'engagement entier.", "This session is part of a monthly commitment: accept or decline the whole commitment.");
        Add("booking.cannot_dispute", "Cette séance ne peut pas être contestée.", "This session cannot be disputed.");
        Add("booking.decision_invalid", "Décision invalide.", "Invalid decision.");
        Add("booking.start_time_invalid", "Heure de début invalide.", "Invalid start time.");
        Add("booking.partial_refund_amount", "Indique le montant remboursé pour un remboursement partiel.", "Enter the refunded amount for a partial refund.");
        Add("booking.phone_required", "Indique ton numéro Mobile Money.", "Enter your Mobile Money number.");
        Add("booking.end_after_start", "L'heure de fin doit être après l'heure de début.", "The end time must be after the start time.");
        Add("booking.duration_multiple", "La durée d'une séance doit être un multiple de 30 minutes (30 minutes minimum).", "A session's length must be a multiple of 30 minutes (30 minutes minimum).");
        AddPattern("booking.dispute_window", "La fenêtre de contestation de {0} h est dépassée.", "The {0}-hour dispute window has passed.");
        Add("booking.report_after_session", "Le compte-rendu n'est disponible qu'après la séance.", "The report is only available after the session.");
        Add("booking.engagement_payment_in_progress", "Le paiement de cet engagement mensuel est en cours : annule l'engagement entier.", "Payment for this monthly commitment is in progress: cancel the whole commitment.");
        Add("booking.payment_unavailable", "Le service de paiement est momentanément indisponible. Réessaie dans quelques minutes.", "The payment service is temporarily unavailable. Try again in a few minutes.");
        Add("booking.amount_invalid", "Montant de séance invalide.", "Invalid session amount.");
        Add("booking.done_only_confirmed", "Seule une séance confirmée peut être marquée effectuée.", "Only a confirmed session can be marked as done.");
        Add("booking.in_person_suspended",
            "Ton présentiel est suspendu : cette demande présentielle ne peut pas être acceptée. Elle a été refusée et le payeur remboursé intégralement, sans frais pour toi.",
            "Your in-person sessions are suspended: this in-person request cannot be accepted. It was declined and the payer fully refunded, at no cost to you.");
        Add("booking.done_after_end", "Tu ne peux marquer cette séance effectuée qu'après son heure de fin prévue.", "You can only mark this session as done after its scheduled end time.");
        Add("booking.start_on_half_hour", "Une séance commence à l'heure pile ou à la demie (tranches de 30 min).", "A session starts on the hour or the half hour (30-minute steps).");
        AddPattern("booking.group_size", "Une séance compte de 1 à {0} élèves.", "A session has 1 to {0} students.");
        AddPattern("booking.max_duration", "Une séance ne peut pas dépasser {0} h.", "A session cannot last more than {0} h.");

        // ── Engagement mensuel ───────────────────────────────────────────────
        Add("engagement.not_offered", "Ce tuteur ne propose pas l'engagement mensuel.", "This tutor does not offer monthly commitments.");
        Add("engagement.already_renewed", "Cet engagement a déjà été renouvelé.", "This commitment has already been renewed.");
        Add("engagement.paid_by_other", "Cet engagement a été réservé et payé par quelqu'un d'autre : demande-lui de l'annuler.", "This commitment was booked and paid for by someone else: ask them to cancel it.");
        Add("engagement.cannot_cancel", "Cet engagement ne peut plus être annulé.", "This commitment can no longer be cancelled.");
        Add("engagement.no_auto_renew", "Cet engagement ne peut plus être renouvelé automatiquement.", "This commitment can no longer be renewed automatically.");
        Add("engagement.request_not_pending", "Cette demande d'engagement n'est plus en attente.", "This commitment request is no longer pending.");
        Add("engagement.auto_renew_attempted", "La tentative de renouvellement automatique de ce mois a déjà eu lieu : renouvelle manuellement.", "This month's automatic renewal has already been attempted: renew manually.");
        Add("engagement.response_expired", "Le délai de réponse est dépassé : la demande va être annulée et le payeur remboursé.", "The response time has passed: the request will be cancelled and the payer refunded.");
        AddPattern("engagement.payment_refused", "Le paiement a été refusé par l'opérateur mobile money. Vérifie ton numéro et l'opérateur choisi. ({0})", "The payment was declined by the mobile money operator. Check your number and the operator chosen. ({0})");
        Add("engagement.auto_renew_balance_only", "Le renouvellement automatique n'est possible qu'avec un paiement par solde.", "Automatic renewal is only available when paying from your balance.");
        Add("engagement.auto_renew_balance_paid", "Le renouvellement automatique n'est possible que pour un engagement payé par solde.", "Automatic renewal is only available for a commitment paid from the balance.");
        Add("engagement.amount_invalid", "Montant d'engagement invalide.", "Invalid commitment amount.");
        Add("engagement.renew_only_active", "Seul un engagement en cours peut être renouvelé.", "Only an active commitment can be renewed.");
        Add("engagement.in_person_suspended",
            "Ton présentiel est suspendu : cet engagement présentiel ne peut pas être accepté. Il a été refusé et le payeur remboursé intégralement, sans frais pour toi.",
            "Your in-person sessions are suspended: this in-person commitment cannot be accepted. It was declined and the payer fully refunded, at no cost to you.");
        Add("engagement.slot_taken", "Un des créneaux vient d'être réservé par quelqu'un d'autre. Vérifie le devis et réessaie.", "One of the slots has just been booked by someone else. Check the quote and try again.");
        Add("engagement.plan.choose_slot", "Choisis au moins un créneau hebdomadaire.", "Choose at least one weekly slot.");
        Add("engagement.plan.overlap", "Deux créneaux du même jour se chevauchent.", "Two slots on the same day overlap.");
        Add("engagement.plan.day_invalid", "Jour de la semaine invalide.", "Invalid day of the week.");
        AddPattern("engagement.plan.max_slots", "Un engagement mensuel compte au plus {0} créneaux par semaine.", "A monthly commitment has at most {0} slots per week.");
        Add("engagement.plan.overnight", "Une séance ne peut pas déborder sur le jour suivant.", "A session cannot run into the next day.");

        // ── Attributions par un établissement ou un parent ───────────────────
        Add("assignment.not_found", "Attribution introuvable.", "Assignment not found.");
        Add("assignment.already_ended", "Cette attribution est déjà terminée.", "This assignment has already ended.");
        Add("assignment.not_pending", "Cette attribution n'est plus en attente.", "This assignment is no longer pending.");
        Add("assignment.not_yours", "Cette attribution ne te concerne pas.", "This assignment does not concern you.");
        Add("assignment.already_active", "Une attribution est déjà en cours avec ce tuteur pour au moins un de ces élèves.", "An assignment is already active with this tutor for at least one of these students.");

        // ── Avis et signalements ─────────────────────────────────────────────
        Add("review.not_found", "Avis introuvable.", "Review not found.");
        Add("review.reported", "Avis signalé. L'équipe WinPlus va l'examiner.", "Review reported. The WinPlus team will look into it.");
        Add("review.already_reported", "Cet avis a déjà été signalé.", "This review has already been reported.");
        Add("review.not_your_profile", "Cet avis ne concerne pas ton profil.", "This review is not about your profile.");
        Add("review.rating_range", "La note doit être comprise entre 1 et 5.", "The rating must be between 1 and 5.");
        Add("review.participants_only", "Seuls les participants et le payeur de cette séance peuvent la noter.", "Only the participants and the payer of this session can rate it.");
        Add("review.already_rated", "Tu as déjà noté cette séance.", "You have already rated this session.");
        Add("review.only_done", "Tu ne peux noter qu'une séance effectuée.", "You can only rate a session that took place.");
        Add("review.decision_expected", "Décision attendue : keep (conserver) ou remove (retirer).", "Expected decision: keep or remove.");
        Add("report.not_found", "Signalement introuvable.", "Report not found.");
        Add("report.already_handled", "Ce signalement a déjà été traité.", "This report has already been handled.");
        Add("report.already_reviewed", "Ce signalement a déjà été examiné.", "This report has already been reviewed.");
        Add("report.session_not_accepted", "Cette séance ne peut pas être signalée (elle n'a pas encore été acceptée par le tuteur).", "This session cannot be reported (the tutor has not accepted it yet).");
        Add("report.choose_reason", "Choisis un motif dans la liste.", "Choose a reason from the list.");
        Add("report.describe", "Décris ce qui s'est passé (10 caractères au moins).", "Describe what happened (at least 10 characters).");
        Add("report.lift_reason", "Indique le motif de la levée (examen réalisé, conclusions).", "Give the reason for lifting the suspension (review carried out, conclusions).");
        Add("report.in_person_not_suspended", "Le présentiel de ce tuteur n'est pas suspendu.", "This tutor's in-person sessions are not suspended.");
        Add("report.sent", "Merci : ton signalement a été transmis à l'équipe WinPlus, qui va l'examiner.", "Thank you: your report has been sent to the WinPlus team, who will look into it.");
        Add("report.participants_only", "Seuls les participants et le payeur de cette séance peuvent la signaler.", "Only the participants and the payer of this session can report it.");
        Add("report.already_sent", "Tu as déjà signalé cette séance.", "You have already reported this session.");

        // ── Support de séance et comptes-rendus ──────────────────────────────
        Add("session.not_found", "Séance introuvable.", "Session not found.");
        Add("session.not_found_or_forbidden", "Session introuvable ou non autorisée.", "Session not found or not allowed.");
        Add("session.material.no_topic", "Aucun sujet n'a été indiqué pour cette séance : précise ce que tu veux travailler dans la consigne.", "No topic was given for this session: say what you want to work on in the instructions.");
        Add("session.material.already_shared", "Cette version est déjà partagée.", "This version is already shared.");
        Add("session.material.generate_first", "Génère d'abord le support avec WinAI.", "Generate the material with WinAI first.");
        Add("session.material.title_required", "Le support doit avoir un titre.", "The material must have a title.");
        Add("session.material.not_shared", "Le tuteur n'a pas encore partagé le support.", "The tutor has not shared the material yet.");
        Add("session.material.answer_one", "Réponds au moins à une question ou à un exercice.", "Answer at least one question or exercise.");
        Add("session.material.answers_saved", "Tes réponses ont déjà été enregistrées.", "Your answers have already been saved.");
        Add("session.material.answers_sent", "Tu as déjà envoyé tes réponses pour cette version du support.", "You have already sent your answers for this version of the material.");
        Add("insights.no_report", "Aucun compte-rendu de séance disponible pour cet élève. Génère d'abord un compte-rendu depuis l'onglet Cours particuliers.", "No session report is available for this student. Generate a report from the Private lessons tab first.");
        Add("insights.no_session", "Aucune séance réalisée avec cet élève.", "No session has taken place with this student.");
        Add("insights.not_enough_data", "Pas encore assez de séances ou d'avis ce mois-ci pour générer un rapport.", "Not enough sessions or reviews this month to generate a report yet.");

        // ── Sessions d'enseignement (cours en direct) ────────────────────────
        Add("teaching.full", "Cette session est complète.", "This session is full.");
        Add("teaching.already_cancelled", "Cette session est déjà annulée.", "This session is already cancelled.");
        Add("teaching.closed", "Cette session n'accepte plus d'inscriptions.", "This session no longer accepts registrations.");
        Add("teaching.payment_failed", "Impossible d'initier le paiement pour cette session.", "The payment for this session could not be started.");
        Add("teaching.price_required", "Indique un prix pour une session payante.", "Enter a price for a paid session.");
        Add("teaching.title_too_short", "Le titre doit contenir au moins 3 caractères.", "The title must be at least 3 characters long.");
        Add("teaching.phone_required", "Numéro Mobile Money requis pour une session payante.", "A Mobile Money number is required for a paid session.");
        Add("teaching.already_registered", "Tu es déjà inscrit à cette session.", "You are already registered for this session.");
        Add("teaching.type_invalid", "Type de session invalide.", "Invalid session type.");

        // ── Vérification du répétiteur (pièce d'identité, entretien, caution) ─
        Add("verification.id_front_required", "Ajoute la photo du recto de ta pièce d'identité.", "Add a photo of the front of your ID document.");
        AddVariant("verification.id_front_required", "Ajoute la photo du recto de la pièce d'identité.", "Add a photo of the front of the ID document.");
        Add("verification.selfie_required", "Ajoute un selfie (photo de ton visage).", "Add a selfie (a photo of your face).");
        Add("verification.interview_selfie_required", "Ajoute le selfie pris pendant l'entretien.", "Add the selfie taken during the interview.");
        Add("verification.interview_notes_first", "Enregistre d'abord tes notes d'entretien (20 caractères au moins).", "Save your interview notes first (at least 20 characters).");
        Add("verification.send_failed", "Envoi impossible pour l'instant. Réessaie dans quelques minutes.", "Sending is unavailable right now. Try again in a few minutes.");
        Add("verification.activate_profile_first", "Active d'abord ton profil tuteur pour demander une vérification.", "Activate your tutor profile first to request verification.");
        Add("verification.endorsement_not_found", "Caution introuvable.", "Endorsement not found.");
        Add("verification.submission_handled", "Ce dépôt a déjà été traité.", "This submission has already been handled.");
        Add("verification.no_tutor_profile", "Ce professeur n'a pas encore de profil tuteur.", "This teacher does not have a tutor profile yet.");
        Add("verification.tutor_not_in_school", "Ce tuteur n'est pas rattaché à votre établissement.", "This tutor is not attached to your school.");
        Add("verification.interview_already_done", "Cet entretien est déjà terminé.", "This interview is already finished.");
        AddVariant("verification.interview_already_done", "Cet entretien est terminé.", "This interview is finished.");
        Add("verification.interview_not_held", "Cet entretien n'a pas eu lieu.", "This interview did not take place.");
        Add("verification.endorsement_revoked", "Cette caution est déjà révoquée.", "This endorsement has already been revoked.");
        Add("verification.endorsement_not_yours", "Cette caution n'est pas celle de votre établissement.", "This endorsement does not belong to your school.");
        Add("verification.interview_form", "Choisis la forme de l'entretien : visio ou rencontre.", "Choose the interview format: video call or meeting.");
        Add("verification.endorsement_describe", "Décris comment votre établissement a vérifié ce tuteur (20 caractères au moins).", "Describe how your school verified this tutor (at least 20 characters).");
        Add("verification.submission_not_found", "Dépôt introuvable.", "Submission not found.");
        Add("verification.interview_not_found", "Entretien introuvable.", "Interview not found.");
        Add("verification.check_date", "Indique la date de la vérification (aujourd'hui ou avant).", "Enter the verification date (today or earlier).");
        Add("verification.interview_datetime", "Indique la date et l'heure de l'entretien.", "Enter the date and time of the interview.");
        Add("verification.checked_by", "Indique la personne de l'établissement qui a vérifié ce tuteur.", "Name the person at the school who verified this tutor.");
        Add("verification.meeting_city", "Indique la ville de la rencontre.", "Enter the city of the meeting.");
        Add("verification.video_link", "Indique le lien de la visio (https://…).", "Enter the video call link (https://…).");
        Add("verification.meeting_place", "Indique le lieu de la rencontre.", "Enter the place of the meeting.");
        Add("verification.reason_required", "Indique le motif : il est transmis au tuteur.", "Give the reason: it is sent to the tutor.");
        Add("verification.refusal_reason_required", "Indique le motif du refus : il est transmis au tuteur.", "Give the reason for the refusal: it is sent to the tutor.");
        Add("verification.availability_required", "Indique tes disponibilités (jours et heures).", "Enter your availability (days and times).");
        Add("verification.files_deleted", "Les fichiers de ce dépôt ont été supprimés (règle de conservation).", "The files of this submission have been deleted (retention rule).");
        Add("verification.interview_first", "Planifie et mène l'entretien avant d'enregistrer son résultat.", "Schedule and hold the interview before recording its outcome.");
        Add("verification.interview_report_required", "Rédige le compte rendu de l'entretien (30 caractères au moins) avant d'enregistrer le résultat.", "Write the interview report (at least 30 characters) before recording the outcome.");
        Add("verification.school_accounts_only", "Réservé aux comptes institution rattachés à un établissement.", "Reserved for institution accounts attached to a school.");
        Add("verification.outcome_invalid", "Résultat invalide (réussi, échoué, absent ou annulé).", "Invalid outcome (passed, failed, absent or cancelled).");
        Add("verification.id_already_valid", "Ta pièce d'identité est déjà validée : aucun nouveau dépôt n'est nécessaire.", "Your ID document is already validated: no new submission is needed.");
        Add("verification.interview_request_pending", "Tu as déjà une demande d'entretien en cours.", "You already have an interview request in progress.");
        Add("verification.id_type_invalid", "Type de pièce invalide (carte d'identité, passeport, titre de séjour, permis de conduire ou autre).", "Invalid document type (identity card, passport, residence permit, driving licence or other).");
        Add("verification.already_endorsed", "Votre établissement cautionne déjà ce tuteur.", "Your school already endorses this tutor.");
        AddPattern("verification.file_missing", "{0} : fichier manquant.", "{0}: file missing.");
        AddPattern("verification.file_too_large", "{0} : fichier trop volumineux (8 Mo maximum).", "{0}: file too large (8 MB maximum).");
        AddPattern("verification.file_content_invalid", "{0} : le contenu du fichier ne correspond pas à une image ou à un PDF valide.", "{0}: the file content is not a valid image or PDF.");
        Add("supervision.group_not_found", "Groupe introuvable.", "Group not found.");
        Add("supervision.register_unknown", "Registre inconnu.", "Unknown register.");

        // ── Visio et enregistrements ─────────────────────────────────────────
        Add("visio.session_ended", "Cette séance est terminée.", "This session has ended.");
        Add("visio.upload_invalid", "Dépôt invalide.", "Invalid upload.");
        Add("visio.file_size", "Fichier vide ou trop volumineux (4 Go au plus).", "Empty or oversized file (4 GB at most).");
        Add("visio.format", "Format non pris en charge : déposez une vidéo WebM ou MP4.", "Unsupported format: upload a WebM or MP4 video.");
        Add("visio.room_opens", "La salle ouvre 30 minutes avant le début de la séance.", "The room opens 30 minutes before the session starts.");
        Add("visio.not_configured", "La visio n'est pas configurée.", "Video calls are not configured.");
        Add("visio.file_not_received", "Le fichier n'est pas arrivé dans le stockage. Recommencez le dépôt.", "The file did not reach storage. Upload it again.");
        Add("visio.presence_invalid", "Signal de présence invalide.", "Invalid presence signal.");
        Add("visio.presence_closed", "La salle est fermée : présence non comptée.", "The room is closed: presence not counted.");
        Add("visio.storage_unavailable", "Stockage indisponible pour l'instant. Réessayez dans quelques minutes.", "Storage is unavailable right now. Try again in a few minutes.");

        // Suivi de l'enfant par le parent : demandes de rapport au tuteur (14/12/2026)
        Add("parent_follow.tutor_not_found", "Tuteur introuvable.", "Tutor not found.");
        Add("parent_follow.tutor_not_following", "Ce tuteur ne suit pas votre enfant.", "This tutor does not follow your child.");
        Add("parent_follow.message_too_long", "Message trop long (1000 caractères au plus).", "Message too long (1000 characters at most).");
        Add("parent_follow.already_pending", "Une demande de rapport est déjà en attente auprès de ce tuteur.", "A report request is already pending with this tutor.");
        Add("parent_follow.request_not_found", "Demande introuvable.", "Request not found.");
        Add("parent_follow.already_answered", "Cette demande a déjà reçu une réponse.", "This request has already been answered.");
        Add("parent_follow.report_too_short", "Le rapport doit faire au moins 30 caractères.", "The report must be at least 30 characters long.");
        Add("parent_follow.report_too_long", "Rapport trop long (8000 caractères au plus).", "Report too long (8000 characters at most).");
        Add("parent_follow.decline_reason_required", "Indiquez au parent pourquoi vous ne pouvez pas faire ce rapport.", "Tell the parent why you cannot write this report.");
        Add("parent_follow.bad_frequency", "Fréquence non prise en charge (toutes les 2 semaines ou chaque mois).", "Unsupported frequency (every 2 weeks or every month).");
        Add("parent_follow.course_not_followed", "Votre enfant ne suit pas cette formation.", "Your child is not enrolled in this course.");
        Add("parent_follow.section_not_found", "Chapitre introuvable dans cette formation.", "Chapter not found in this course.");
        Add("parent_follow.deadline_past", "L'échéance doit être aujourd'hui ou plus tard.", "The deadline must be today or later.");
        Add("admin_catalog.same_subject", "Choisissez une autre fiche que celle achetée.", "Pick a different item from the one purchased.");
    }
}
