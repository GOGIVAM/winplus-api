-- Migration: TutorCv (07/12/2026)
-- CV des tuteurs : parcours (diplômes et formations, expériences, certifications) saisi dans
-- l'espace professeur et affiché sur la fiche publique du catalogue des tuteurs, avec un CV PDF
-- facultatif.
--   * table "TutorCvEntries" (une ligne par élément du parcours, supprimée avec le profil) ;
--   * "TutorProfiles"."CvFileUrl" et "CvUpdatedAt".
-- Equivalent EF : Models/Entities/TutorCvEntry.cs, TutorProfile.CvEntries / CvFileUrl / CvUpdatedAt.
--
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : aucune colonne retirée ni renommée, aucune donnée modifiée.

CREATE TABLE IF NOT EXISTS "TutorCvEntries" (
    "Id"             SERIAL PRIMARY KEY,
    "TutorProfileId" INTEGER      NOT NULL REFERENCES "TutorProfiles"("Id") ON DELETE CASCADE,
    "Kind"           VARCHAR(20)  NOT NULL DEFAULT 'education',
    "Title"          VARCHAR(150) NOT NULL,
    "Organization"   VARCHAR(150) NULL,
    "Location"       VARCHAR(100) NULL,
    "StartYear"      INTEGER      NULL,
    "EndYear"        INTEGER      NULL,
    "IsCurrent"      BOOLEAN      NOT NULL DEFAULT FALSE,
    "Description"    VARCHAR(600) NULL,
    "SortOrder"      INTEGER      NOT NULL DEFAULT 0,
    "CreatedAt"      TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS "IX_TutorCvEntries_TutorProfileId_SortOrder"
    ON "TutorCvEntries" ("TutorProfileId", "SortOrder");

ALTER TABLE "TutorProfiles" ADD COLUMN IF NOT EXISTS "CvFileUrl" TEXT NULL;
ALTER TABLE "TutorProfiles" ADD COLUMN IF NOT EXISTS "CvUpdatedAt" TIMESTAMP WITH TIME ZONE NULL;
