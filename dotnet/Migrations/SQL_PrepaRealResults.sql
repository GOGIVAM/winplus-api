-- Migration: PrepaRealResults (07/12/2026, lot 3 étape 11)
-- Résultats réels des candidats de prépa à l'examen visé par leur session (admis, échoué, absent, mention),
-- saisis par l'établissement, et choix de publier le taux de réussite (affiché seulement à partir de
-- 5 candidats présents, avec leur nombre et l'année).
-- Equivalent EF : Models/Entities/PrepaRealResult.cs, Data/ApplicationDbContext.PrepaRealResults.cs.
--
-- Prérequis : tables Institutions, Users, StudyGroups.
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : deux nouvelles tables, aucune donnée existante modifiée.
-- À exécuter AVANT le déploiement du code.

CREATE TABLE IF NOT EXISTS "PrepaRealResults" (
    "Id"              SERIAL PRIMARY KEY,
    "InstitutionId"   INTEGER NOT NULL REFERENCES "Institutions" ("Id") ON DELETE CASCADE,
    "GroupId"         INTEGER NOT NULL REFERENCES "StudyGroups" ("Id") ON DELETE CASCADE,
    "StudentId"       INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE CASCADE,
    "ExamType"        VARCHAR(20) NULL,
    "ConcoursEventId" INTEGER NULL,
    "ExamLabel"       VARCHAR(200) NOT NULL,
    "Year"            INTEGER NOT NULL,
    "Outcome"         VARCHAR(12) NOT NULL,
    "Mention"         VARCHAR(60) NULL,
    "EnteredByUserId" INTEGER NOT NULL,
    "UpdatedAt"       TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_PrepaRealResults_GroupId_StudentId" ON "PrepaRealResults" ("GroupId", "StudentId");
CREATE INDEX IF NOT EXISTS "IX_PrepaRealResults_InstitutionId" ON "PrepaRealResults" ("InstitutionId");
CREATE INDEX IF NOT EXISTS "IX_PrepaRealResults_StudentId" ON "PrepaRealResults" ("StudentId");

CREATE TABLE IF NOT EXISTS "PrepaResultSettings" (
    "InstitutionId"      INTEGER PRIMARY KEY REFERENCES "Institutions" ("Id") ON DELETE CASCADE,
    "PublishSuccessRate" BOOLEAN NOT NULL DEFAULT FALSE,
    "UpdatedAt"          TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now()
);
