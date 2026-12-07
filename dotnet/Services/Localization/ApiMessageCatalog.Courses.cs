namespace Backend.Services.Localization;

public static partial class ApiMessageCatalog
{
    /// <summary>Formations (création, catalogue, lecteur, inscription, certificat), contenus du professeur.</summary>
    private static void RegisterCourses()
    {
        Add("course.not_found", "Formation introuvable.", "Course not found.");
        Add("course.section_not_found", "Section introuvable.", "Section not found.");
        Add("course.lesson_not_found", "Leçon introuvable.", "Lesson not found.");
        Add("course.exam_not_found", "Examen introuvable.", "Exam not found.");
        Add("course.exam_not_in_course", "Examen introuvable dans cette formation.", "Exam not found in this course.");
        Add("course.final_exam_quiz_not_found", "Quiz introuvable pour l'examen final.", "No quiz found for the final exam.");
        Add("course.alert_not_found", "Alerte introuvable.", "Alert not found.");
        Add("course.title_length", "Le titre doit contenir entre 3 et 255 caractères.", "The title must be between 3 and 255 characters long.");
        Add("course.description_too_long", "La description ne peut pas dépasser 300 caractères.", "The description cannot exceed 300 characters.");
        Add("course.threshold_range", "Le seuil doit être entre 1 et 90 jours.", "The threshold must be between 1 and 90 days.");
        Add("course.rating_range", "La note doit être entre 1 et 5.", "The rating must be between 1 and 5.");
        Add("course.delete_draft_only", "Seules les formations en brouillon peuvent être supprimées. Archivez les autres.",
            "Only draft courses can be deleted. Archive the others.");
        Add("course.submit_draft_only", "La formation doit être en brouillon pour être soumise.", "The course must be a draft to be submitted.");
        Add("course.submit_needs_lesson", "Ajoutez au moins une leçon publiée avant de soumettre.", "Add at least one published lesson before submitting.");
        Add("course.locked_in_review", "Impossible de modifier une formation en cours de validation.", "A course under review cannot be edited.");
        Add("course.paid_buy_first", "Cette formation est payante : achète-la pour y accéder (l'accès s'ouvre dès la confirmation du paiement).",
            "This course is paid: buy it to get access (access opens as soon as the payment is confirmed).");
        Add("course.content_buy_first", "Achète ce contenu avant de l'ajouter à une formation.", "Buy this content before adding it to a course.");
        Add("course.certificate_not_ready", "Aucun certificat pour l'instant : termine la formation à 100 %.", "No certificate yet: complete the course to 100%.");
        Add("course.certificate_not_complete", "La formation n'est pas terminée à 100%.", "The course is not 100% complete.");
        Add("course.certificate_disabled", "Le certificat n'est pas activé pour cette formation.", "The certificate is not enabled for this course.");
        Add("course.message_empty", "Message vide.", "The message is empty.");
        Add("course.query_too_short", "Requête trop courte.", "The search text is too short.");
        Add("course.query_required", "Le texte de recherche est obligatoire.", "The search text is required.", "q is required");
        AddPattern("course.reason_min_length", "Un motif d'au moins {0} caractères est obligatoire.", "A reason of at least {0} characters is required.");
        AddPattern("course.reject_reason_required", "Le motif du rejet est obligatoire ({0} caractères au moins) : il est envoyé au formateur.",
            "A rejection reason is required (at least {0} characters): it is sent to the instructor.");

        // Confirmations
        Add("course.updated", "Formation mise à jour.", "Course updated.");
        Add("course.deleted", "Formation supprimée.", "Course deleted.");
        Add("course.submitted", "Formation soumise à validation.", "Course submitted for review.");
        Add("course.published", "Formation publiée.", "Course published.");
        Add("course.rejected", "Formation rejetée.", "Course rejected.");
        Add("course.purchased", "Formation achetée : accès ouvert.", "Course purchased: access is open.");
        Add("course.section_updated", "Section mise à jour.", "Section updated.");
        Add("course.section_deleted", "Section supprimée.", "Section deleted.");
        Add("course.sections_reordered", "Sections réordonnées.", "Sections reordered.");
        Add("course.lesson_updated", "Leçon mise à jour.", "Lesson updated.");
        Add("course.lesson_deleted", "Leçon supprimée.", "Lesson deleted.");
        Add("course.lessons_reordered", "Leçons réordonnées.", "Lessons reordered.");
        Add("course.review_saved", "Avis enregistré.", "Review saved.");

        // Inscriptions
        Add("enrollment.not_found", "Inscription introuvable.", "Enrollment not found.");
        Add("enrollment.not_found_for_user", "Inscription introuvable pour cet utilisateur.", "Enrollment not found for this user.");
        AddPattern("enrollment.id_not_found", "Inscription {0} introuvable.", "Enrollment {0} not found.");
        AddPattern("enrollment.subject_not_found", "Contenu {0} introuvable.", "Subject {0} not found.");
        Add("enrollment.already", "Déjà inscrit.", "Already enrolled.");
        Add("enrollment.done", "Inscription réussie.", "Enrolled successfully.");
        Add("enrollment.reactivated", "Inscription réactivée.", "Enrollment reactivated.");
        Add("enrollment.unenrolled", "Désinscription effectuée.", "Successfully unenrolled from course.");
        Add("enrollment.unenroll_window_passed", "Désinscription impossible : le délai de 7 jours est dépassé.",
            "Cannot unenroll: the 7-day unenroll window has passed.");
        Add("enrollment.buy_first", "Veuillez acheter ce contenu pour pouvoir vous y inscrire.", "Please buy this content before enrolling.");
        Add("enrollment.progress_range", "La progression doit être comprise entre 0 et 100.", "Progress percentage must be between 0 and 100.");

        // Contenus et publications du professeur
        Add("content.not_found", "Contenu introuvable.", "Content not found.");
        Add("content.exam_not_found", "Épreuve introuvable.", "Exam paper not found.");
        Add("content.question_not_found", "Question introuvable.", "Question not found.");
        Add("content.publication_not_found", "Publication introuvable ou non autorisée.", "Publication not found or not allowed.");
        Add("content.already_sold", "Cette publication a déjà été vendue : elle ne peut être qu'archivée.", "This publication has already been sold: it can only be archived.");
        Add("content.in_review", "Ce contenu est en cours de révision : impossible de le modifier tant qu'il n'a pas été validé ou renvoyé.",
            "This content is under review: it cannot be edited until it has been approved or sent back.");
        Add("content.status_invalid", "Statut invalide.", "Invalid status.");
        Add("content.duration_invalid", "Durée invalide.", "Invalid duration.");
        Add("content.no_questions", "Aucune question fournie.", "No question was provided.");
        Add("content.teachers_only", "Réservé aux professeurs.", "Teachers only.");
        Add("content.winai_unavailable", "Le service de génération WinAI est temporairement indisponible. Réessaie dans quelques instants.",
            "The WinAI generation service is temporarily unavailable. Try again in a few moments.");
        Add("content.exam_access_needed", "Achetez cette épreuve ou un abonnement qui la couvre pour lancer l'évaluation.",
            "Buy this exam paper, or a subscription that covers it, to start the assessment.");
    }

    /// <summary>Classes du professeur, cahier de textes, emploi du temps, liaisons professeur et élève, devoirs, quiz.</summary>
    private static void RegisterClasses()
    {
        Add("class.not_found", "Classe introuvable.", "Class not found.");
        // Sessions de prépa : examen visé (lot 3, étape 9).
        Add("session.exam_unknown", "Examen inconnu.", "Unknown exam.");
        // Concours blancs de prépa (lot 3, étape 10).
        Add("contest.title_required", "Donnez un titre au concours blanc.", "Give the mock competitive exam a title.");
        Add("contest.group_required", "Choisissez au moins une session.", "Choose at least one session.");
        Add("contest.group_not_found", "Session introuvable.", "Session not found.");
        Add("contest.paper_required", "Ajoutez au moins une épreuve.", "Add at least one paper.");
        Add("contest.too_many_papers", "Douze épreuves au plus.", "Twelve papers at most.");
        Add("contest.paper_subject", "Choisissez la matière de chaque épreuve.", "Choose the subject of each paper.");
        Add("contest.coefficient", "Coefficient entre 0,5 et 20.", "Coefficient between 0.5 and 20.");
        Add("contest.max_mark", "Barème entre 1 et 200.", "Marking scale between 1 and 200.");
        Add("contest.places", "Nombre de places invalide.", "Invalid number of places.");
        Add("contest.marks_on_20", "Les notes se donnent sur 20.", "Marks are out of 20.");
        Add("contest.not_found", "Concours blanc introuvable.", "Mock competitive exam not found.");
        Add("contest.candidate_not_found", "Candidat introuvable.", "Candidate not found.");
        Add("contest.mark_out_of_scale", "Note hors du barème de l'épreuve.", "Mark outside the paper's scale.");
        Add("prepa.result_exam_required", "Choisissez d'abord l'examen visé par la session.", "First choose the exam the session prepares for.");
        Add("prepa.result_outcome_unknown", "Résultat inconnu.", "Unknown result.");
        Add("prepa.result_mention_too_long", "Mention trop longue (60 caractères au plus).", "Distinction too long (60 characters at most).");
        Add("prepa.result_public_scope", "Précisez un concours ou un établissement.", "Specify a competitive exam or an institution.");
        // Frais de session de prépa (lot 3, étape 12).
        AddPattern("prepa.fee_too_many_tranches", "{0} tranches au plus.", "{0} instalments at most.");
        Add("prepa.fee_tranche_label", "Chaque tranche a un libellé (100 caractères au plus).", "Each instalment needs a label (100 characters at most).");
        Add("prepa.fee_tranche_amount", "Chaque tranche a un montant entier en FCFA, de 1 à 10 000 000.", "Each instalment needs a whole FCFA amount, from 1 to 10,000,000.");
        Add("prepa.fee_tranche_due_date", "Chaque tranche a une date limite.", "Each instalment needs a due date.");
        Add("prepa.fee_schedule_has_payments", "Des paiements existent déjà : modifiez les tranches au lieu de supprimer les frais.", "Payments already exist: change the instalments instead of removing the fees.");
        Add("prepa.fee_schedule_required", "Fixez d'abord les frais de la session.", "First set the session fees.");
        Add("prepa.fee_method_unknown", "Mode de paiement inconnu.", "Unknown payment method.");
        AddPattern("prepa.fee_over_remaining", "Le montant dépasse le reste à payer ({0} FCFA).", "The amount is more than what is left to pay ({0} FCFA).");
        Add("prepa.fee_note_too_long", "Note trop longue (300 caractères au plus).", "Note too long (300 characters at most).");
        Add("prepa.fee_online_not_removable", "Un paiement en ligne ne se retire pas : remboursez-le.", "An online payment cannot be removed: refund it.");
        Add("prepa.fee_none", "Aucun frais n'est fixé pour cette session.", "No fees are set for this session.");
        Add("prepa.fee_online_minimum", "Le paiement en ligne est d'au moins 100 FCFA.", "Online payments are at least 100 FCFA.");
        Add("prepa.fee_nothing_left", "Il ne reste rien à payer (un paiement est peut-être en attente de confirmation).", "Nothing is left to pay (a payment may be awaiting confirmation).");
        Add("prepa.fee_initiate_failed", "Impossible d'initier le paiement Mobile Money. Réessayez.", "Could not start the Mobile Money payment. Try again.");
        Add("prepa.fee_refund_online_only", "Seul un paiement en ligne se rembourse ici ; un paiement noté se retire de la liste.", "Only online payments are refunded here; a recorded payment is removed from the list.");
        Add("prepa.fee_already_refunded", "Paiement déjà remboursé.", "Payment already refunded.");
        Add("prepa.fee_refund_paid_only", "Seul un paiement confirmé se rembourse.", "Only a confirmed payment can be refunded.");
        Add("prepa.fee_refund_reason", "Indiquez le motif du remboursement.", "Give the reason for the refund.");
        AddPattern("prepa.fee_withdrawable_insufficient", "Frais encaissés disponibles insuffisants : {0} FCFA, {1} FCFA demandés.", "Not enough collected fees available: {0} FCFA, {1} FCFA requested.");
        Add("prepa.fee_refund_phone_unknown", "Numéro du paiement inconnu : remboursez hors WinPlus.", "The paying number is unknown: refund outside WinPlus.");
        Add("session.concours_not_found", "Concours introuvable.", "Competitive exam not found.");
        Add("session.exam_date_required", "Indiquez la date de l'examen.", "Enter the exam date.");
        Add("session.exam_date_invalid", "Date d'examen invalide.", "Invalid exam date.");
        Add("class.not_allowed", "Classe non autorisée.", "You are not allowed to use this class.");
        Add("class.not_found_or_not_allowed", "Classe introuvable ou non autorisée.", "Class not found or not allowed.");
        Add("class.name_invalid", "Nom de classe invalide.", "Invalid class name.");
        Add("class.name_length", "Le nom de la classe doit contenir entre 2 et 150 caractères.", "The class name must be between 2 and 150 characters long.");
        Add("class.name_taken", "Vous avez déjà une classe portant ce nom.", "You already have a class with this name.");
        Add("class.level_required", "Le niveau est obligatoire.", "The level is required.");
        Add("class.year_required", "L'année académique est obligatoire.", "The academic year is required.");
        Add("class.has_students", "Cette classe contient des élèves : retirez-les d'abord, ou désactivez la classe au lieu de la supprimer.",
            "This class has students: remove them first, or deactivate the class instead of deleting it.");
        Add("class.student_not_in_class", "Élève non trouvé dans cette classe.", "Student not found in this class.");
        Add("class.student_or_email_required", "Indiquez l'élève ou son adresse e-mail.", "Provide the student or their email address.", "studentId ou email requis.");
        // Rédaction propre à l'ajout d'un élève : ne pas la rapprocher d'un autre refus (demande de la sécurité).
        Add("class.no_account_with_email", "Aucun compte WinPlus avec cet email.", "No WinPlus account with this email.");
        Add("class.content_already_assigned", "Ce contenu est déjà assigné à cette classe.", "This content is already assigned to this class.");
        AddPattern("class.plan_max_students", "Votre plan permet {0} élèves par classe. Passez à un plan supérieur pour en ajouter.",
            "Your plan allows {0} students per class. Upgrade your plan to add more.");
        AddPattern("class.plan_max_classes", "Votre plan permet {0} classe(s) active(s). Archivez une classe ou passez à un plan supérieur.",
            "Your plan allows {0} active class(es). Archive a class or upgrade your plan.");

        // Cahier de textes et emploi du temps
        Add("class.logbook_entry_not_found", "Entrée introuvable.", "Entry not found.");
        Add("class.timetable_slot_not_found", "Créneau introuvable.", "Time slot not found.");
        Add("class.timetable_nothing_to_import", "Aucune semaine à importer.", "No week to import.");

        // Liaisons professeur et élève
        Add("link.already_active", "Liaison déjà active.", "This link is already active.");
        Add("link.invitation_already_sent", "Invitation déjà envoyée.", "Invitation already sent.");
        Add("link.self", "Impossible de se lier à soi-même.", "You cannot link to yourself.");
        Add("link.own_invitation", "Vous ne pouvez pas accepter votre propre invitation.", "You cannot accept your own invitation.");
        Add("link.teacher_student_only", "La liaison doit être entre un professeur et un élève.", "The link must be between a teacher and a student.");

        Add("group.members_related_only", "Tu ne peux ajouter que des personnes avec qui tu es déjà en relation (lien, classe, groupe ou conversation).",
            "You can only add people you are already connected with (link, class, group or conversation).");

        // Devoirs
        Add("homework.not_found", "Devoir introuvable.", "Homework not found.");
        Add("homework.not_found_or_not_allowed", "Devoir introuvable ou non autorisé.", "Homework not found or not allowed.");
        Add("homework.submission_not_found", "Copie introuvable.", "Submission not found.");
        Add("homework.quiz_or_exam_not_found", "Quiz ou épreuve introuvable.", "Quiz or exam paper not found.");
        Add("homework.student_not_in_class", "Cet élève n'est pas dans la classe concernée.", "This student is not in the class concerned.");
        Add("homework.you_not_in_class", "Tu n'es pas dans la classe concernée par ce devoir.", "You are not in the class this homework was given to.");
        Add("homework.already_submitted", "Tu as déjà soumis ce devoir.", "You have already submitted this homework.");
        Add("homework.empty_submission", "Ajoute un texte ou un fichier avant de soumettre.", "Add some text or a file before submitting.");
        Add("homework.empty_import", "Ajoute un texte ou un fichier (copie scannée) avant d'importer.", "Add some text or a file (scanned paper) before importing.");
        Add("homework.is_quiz", "Ce devoir est un quiz/épreuve : réponds-y depuis l'écran du quiz, pas par ce formulaire.",
            "This homework is a quiz or exam paper: answer it from the quiz screen, not with this form.");
        AddPattern("homework.score_range", "La note doit être comprise entre 0 et {0}.", "The score must be between 0 and {0}.");

        // Quiz
        Add("quiz.not_found", "Quiz introuvable.", "Quiz not found.");
        AddPattern("quiz.id_not_found", "Quiz {0} introuvable.", "Quiz with id {0} not found.");
        Add("quiz.attempt_not_found", "Tentative introuvable.", "Quiz attempt not found.");
        AddPattern("quiz.attempt_id_not_found", "Tentative {0} introuvable.", "Attempt {0} not found.");
        Add("quiz.no_questions", "Ce quiz ne contient aucune question.", "This quiz has no questions.", "Quiz has no questions");
        Add("quiz.homework_mismatch", "Ce devoir ne correspond pas à ce quiz.", "This homework does not match this quiz.");
        Add("quiz.attempt_kept_for_teacher", "Cette tentative répond à un devoir de classe : elle est conservée pour la correction de ton professeur.",
            "This attempt answers a class homework: it is kept for your teacher to mark.");
        Add("quiz.no_pdf", "Cette épreuve n'a pas de fichier PDF associé.", "This exam paper has no PDF file.");
        Add("quiz.generation_failed", "La génération du quiz a échoué, réessaie dans un instant.", "The quiz could not be generated. Try again in a moment.");
        Add("quiz.generated_already_answered", "Tu as déjà répondu à ce quiz généré par WinAI. Génère-en un nouveau.",
            "You have already answered this WinAI-generated quiz. Generate a new one.");
        Add("quiz.already_answered", "Tu as déjà répondu à ce quiz/épreuve.", "You have already answered this quiz or exam paper.");
        Add("quiz.no_subject_to_train", "Passe un quiz, télécharge une épreuve ou définis un objectif pour qu'on sache sur quelle matière t'entraîner.",
            "Take a quiz, download an exam paper or set a goal so we know which subject to train you on.");
        Add("quiz.hide_own_only", "Tu ne peux masquer que les quiz que tu as toi-même générés.", "You can only hide quizzes you generated yourself.");
        Add("quiz.report_own_only", "Tu ne peux signaler que les quiz que tu as toi-même générés.", "You can only report quizzes you generated yourself.");
        Add("quiz.delete_own_only", "Tu ne peux supprimer que les quiz que tu as toi-même générés.", "You can only delete quizzes you generated yourself.");
        Add("quiz.delete_own_attempts_only", "Tu ne peux supprimer que tes propres tentatives.", "You can only delete your own attempts.");
    }
}
