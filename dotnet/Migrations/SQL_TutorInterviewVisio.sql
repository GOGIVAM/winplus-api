-- Migration: TutorInterviewVisio
-- 30/11/2026 : l'entretien de vérification des répétiteurs (format video) se tient dans la visio WinPlus
-- (Jitsi auto-hébergé, jeton signé par l'API) au lieu d'un lien externe saisi par l'agent.
--   * "DurationMinutes" : durée prévue, qui fixe la fin de la fenêtre d'accès à la salle ;
--   * "RoomKey" : clé aléatoire de la salle, tirée à chaque planification, vidée à l'annulation
--     ou à la clôture (plus aucun jeton délivré).
-- Equivalent EF : Models/Entities/TutorVerification.cs (TutorVerificationInterview).
--
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : aucune colonne retirée ni renommée, aucune donnée modifiée ("MeetingUrl" est gardée pour
-- l'historique des entretiens déjà planifiés avec un lien externe).
-- Indépendant de l'ordre alphabétique : ne touche que "TutorVerificationInterviews", créée par
-- SQL_TutorInPersonVerificationAndReports.sql ; sans cette table, le script ne fait rien.

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'TutorVerificationInterviews') THEN
        ALTER TABLE "TutorVerificationInterviews" ADD COLUMN IF NOT EXISTS "DurationMinutes" INTEGER NOT NULL DEFAULT 45;
        ALTER TABLE "TutorVerificationInterviews" ADD COLUMN IF NOT EXISTS "RoomKey" VARCHAR(64) NULL;
    END IF;
END $$;
