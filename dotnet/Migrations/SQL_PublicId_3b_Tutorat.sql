-- Migration: PublicId_3b_Tutorat
-- 30/11/2026 : plan UUID, lot 3b (tutorat, routes authentifiées). Dote de leur identifiant public "PublicId"
-- (uuid), à côté de la clé entière inchangée : réservations, engagements mensuels, affectations, profils de
-- répétiteur, et dossiers de vérification (contrôles d'identité, entretiens, cautions d'établissement,
-- signalements). Repose sur winplus_ensure_public_id (SQL_PublicId_0_Socle.sql).
-- Equivalent EF : PublicId + HasPublicId() de chaque entité (ApplicationDbContext).
--
-- Idempotent et additif (une colonne et un index par table, aucune donnée existante modifiée).
-- Verrous : petites tables en intégration ; pour la production, voir l'en-tête du socle.

SELECT winplus_ensure_public_id('TutorBookings');
SELECT winplus_ensure_public_id('TutorEngagements');
SELECT winplus_ensure_public_id('TutorAssignments');
SELECT winplus_ensure_public_id('TutorProfiles');
SELECT winplus_ensure_public_id('TutorIdentityChecks');
SELECT winplus_ensure_public_id('TutorVerificationInterviews');
SELECT winplus_ensure_public_id('TutorInstitutionEndorsements');
SELECT winplus_ensure_public_id('TutorReports');
