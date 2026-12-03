-- Migration: PrepaSessionExam (03/12/2026, lot 3 étape 9)
-- Une session de prépa (groupe StudyGroups d'un établissement) vise un examen à une date :
--   * ExamType        : code de l'examen (BEPC, BAC_C, GCE_A, ENSP, CONCOURS…, voir Utils/PrepaExams.cs) ;
--   * ExamDate        : date de l'examen (compte à rebours, lien avec le Coach d'examen des candidats) ;
--   * ConcoursEventId : concours précis du calendrier (ConcoursEvents) quand ExamType = CONCOURS.
-- Equivalent EF : Models/Entities/StudyGroup.cs.
--
-- Prérequis : table StudyGroups.
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : trois colonnes nullables, aucune donnée existante modifiée, pas de clé étrangère (un concours retiré
-- du calendrier ne bloque rien : la session garde son type et sa date).
-- À exécuter AVANT le déploiement du code.

ALTER TABLE "StudyGroups" ADD COLUMN IF NOT EXISTS "ExamType"        VARCHAR(20) NULL;
ALTER TABLE "StudyGroups" ADD COLUMN IF NOT EXISTS "ExamDate"        TIMESTAMP WITH TIME ZONE NULL;
ALTER TABLE "StudyGroups" ADD COLUMN IF NOT EXISTS "ConcoursEventId" INTEGER NULL;
