-- Migration: PrepaMockContests (07/12/2026, lot 3 étape 10)
-- Concours blancs d'un cours de prépa : plusieurs épreuves à coefficient, une note sur 20 par épreuve,
-- moyenne pondérée, classement et admissibilité simulée (nombre de places, seuil, note éliminatoire).
-- Une épreuve se passe en ligne (examen blanc existant, InstitutionMockExams) ou sur copie papier
-- (notes saisies par l'établissement, qui priment aussi sur la note en ligne quand elles existent).
-- Equivalent EF : Models/Entities/PrepaMockContest.cs, Data/ApplicationDbContext.PrepaMockContests.cs.
--
-- Prérequis : tables Institutions, Users ; gen_random_uuid() (PostgreSQL 13+).
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : trois nouvelles tables, aucune donnée existante modifiée.
-- À exécuter AVANT le déploiement du code.

CREATE TABLE IF NOT EXISTS "PrepaMockContests" (
    "Id"                 SERIAL PRIMARY KEY,
    "PublicId"           UUID NOT NULL DEFAULT gen_random_uuid(),
    "InstitutionId"      INTEGER NOT NULL REFERENCES "Institutions" ("Id") ON DELETE CASCADE,
    "CreatedByUserId"    INTEGER NOT NULL,
    "Title"              VARCHAR(200) NOT NULL,
    "GroupIds"           VARCHAR(500) NOT NULL,
    "AdmitCount"         INTEGER NULL,
    "PassMark"           NUMERIC(5,2) NULL,
    "EliminatoryMark"    NUMERIC(5,2) NULL,
    "ResultsPublishedAt" TIMESTAMP WITH TIME ZONE NULL,
    "IsDeleted"          BOOLEAN NOT NULL DEFAULT FALSE,
    "CreatedAt"          TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_PrepaMockContests_PublicId" ON "PrepaMockContests" ("PublicId");
CREATE INDEX IF NOT EXISTS "IX_PrepaMockContests_InstitutionId" ON "PrepaMockContests" ("InstitutionId");

CREATE TABLE IF NOT EXISTS "PrepaMockContestPapers" (
    "Id"          SERIAL PRIMARY KEY,
    "ContestId"   INTEGER NOT NULL REFERENCES "PrepaMockContests" ("Id") ON DELETE CASCADE,
    "Subject"     VARCHAR(100) NOT NULL,
    "Coefficient" NUMERIC(5,2) NOT NULL DEFAULT 1,
    "MaxMark"     NUMERIC(6,2) NOT NULL DEFAULT 20,
    "MockExamId"  INTEGER NULL,
    "SortOrder"   INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS "IX_PrepaMockContestPapers_ContestId" ON "PrepaMockContestPapers" ("ContestId");

CREATE TABLE IF NOT EXISTS "PrepaMockContestMarks" (
    "Id"              SERIAL PRIMARY KEY,
    "PaperId"         INTEGER NOT NULL REFERENCES "PrepaMockContestPapers" ("Id") ON DELETE CASCADE,
    "StudentId"       INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE CASCADE,
    "Mark"            NUMERIC(6,2) NULL,
    "Absent"          BOOLEAN NOT NULL DEFAULT FALSE,
    "EnteredByUserId" INTEGER NOT NULL,
    "UpdatedAt"       TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_PrepaMockContestMarks_Paper_Student" ON "PrepaMockContestMarks" ("PaperId", "StudentId");
CREATE INDEX IF NOT EXISTS "IX_PrepaMockContestMarks_StudentId" ON "PrepaMockContestMarks" ("StudentId");
