-- Migration: ParentFollowExtras
-- Suivi de l'enfant par le parent, compléments du 14/12/2026 :
--   * ParentReportSchedules : rapport régulier du tuteur (toutes les 2 semaines ou chaque mois) ;
--   * Goals.CourseId / Goals.CourseSectionId : objectif lié à une formation en ligne.
-- Equivalent EF : Models/Entities/ParentReportSchedule.cs, Models/Entities/Goal.cs,
-- Data/ApplicationDbContext.ParentFollow.cs.
--
-- Prérequis : tables Users et Goals.
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : aucune colonne retirée ni renommée, aucune donnée existante modifiée.

CREATE TABLE IF NOT EXISTS "ParentReportSchedules" (
    "Id"            SERIAL   PRIMARY KEY,
    "ParentId"      INTEGER  NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "ChildId"       INTEGER  NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "TutorUserId"   INTEGER  NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "FrequencyDays" INTEGER  NOT NULL DEFAULT 14,
    "NextRunAt"     TIMESTAMP WITH TIME ZONE NOT NULL,
    "CreatedAt"     TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
    "LastRunAt"     TIMESTAMP WITH TIME ZONE NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_ParentReportSchedules_ParentId_ChildId_TutorUserId"
    ON "ParentReportSchedules"("ParentId", "ChildId", "TutorUserId");
CREATE INDEX IF NOT EXISTS "IX_ParentReportSchedules_NextRunAt" ON "ParentReportSchedules"("NextRunAt");

ALTER TABLE "Goals" ADD COLUMN IF NOT EXISTS "CourseId" INTEGER NULL;
ALTER TABLE "Goals" ADD COLUMN IF NOT EXISTS "CourseSectionId" INTEGER NULL;
CREATE INDEX IF NOT EXISTS "IX_Goals_UserId_CourseId" ON "Goals"("UserId", "CourseId") WHERE "CourseId" IS NOT NULL;
