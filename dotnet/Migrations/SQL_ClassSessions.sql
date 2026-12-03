-- Migration: ClassSessions (03/12/2026, lot 2 du chantier des trois modes)
-- Séances datées d'un groupe d'établissement (groupe de tutorat, prépa, classe), avec l'appel et le compte rendu
-- envoyé aux parents. Modèle commun aux trois modes (l'appel de l'école, lot 4, s'appuie dessus).
-- Equivalent EF : Models/Entities/ClassSession.cs.
--
-- Prérequis : tables Institutions, StudyGroups, Users ; gen_random_uuid() (PostgreSQL 13+).
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : nouvelles tables, aucune donnée existante modifiée.
-- À exécuter AVANT le déploiement du code.

CREATE TABLE IF NOT EXISTS "ClassSessions" (
    "Id"              SERIAL PRIMARY KEY,
    "PublicId"        UUID NOT NULL DEFAULT gen_random_uuid(),
    "InstitutionId"   INTEGER NOT NULL REFERENCES "Institutions" ("Id") ON DELETE CASCADE,
    "StudyGroupId"    INTEGER NOT NULL REFERENCES "StudyGroups" ("Id") ON DELETE CASCADE,
    "StartsAt"        TIMESTAMP WITH TIME ZONE NOT NULL,
    "DurationMinutes" INTEGER NOT NULL DEFAULT 60,
    "Topic"           VARCHAR(200) NULL,
    "TimetableSlotId" INTEGER NULL,
    "Report"          VARCHAR(4000) NULL,
    "HomeworkText"    VARCHAR(2000) NULL,
    "ReportSentAt"    TIMESTAMP WITH TIME ZONE NULL,
    "CreatedByUserId" INTEGER NOT NULL,
    "CreatedAt"       TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
    "UpdatedAt"       TIMESTAMP WITH TIME ZONE NULL,
    "IsDeleted"       BOOLEAN NOT NULL DEFAULT FALSE
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_ClassSessions_PublicId" ON "ClassSessions" ("PublicId");
CREATE INDEX IF NOT EXISTS "IX_ClassSessions_StudyGroupId_StartsAt" ON "ClassSessions" ("StudyGroupId", "StartsAt");
CREATE INDEX IF NOT EXISTS "IX_ClassSessions_InstitutionId" ON "ClassSessions" ("InstitutionId");

CREATE TABLE IF NOT EXISTS "ClassAttendance" (
    "Id"                SERIAL PRIMARY KEY,
    "ClassSessionId"    INTEGER NOT NULL REFERENCES "ClassSessions" ("Id") ON DELETE CASCADE,
    "StudentId"         INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE CASCADE,
    "Status"            VARCHAR(20) NOT NULL DEFAULT 'present',
    "Note"              VARCHAR(500) NULL,
    "RecordedByUserId"  INTEGER NOT NULL,
    "RecordedAt"        TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
    "ParentsNotifiedAt" TIMESTAMP WITH TIME ZONE NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_ClassAttendance_Session_Student" ON "ClassAttendance" ("ClassSessionId", "StudentId");
CREATE INDEX IF NOT EXISTS "IX_ClassAttendance_StudentId" ON "ClassAttendance" ("StudentId");
