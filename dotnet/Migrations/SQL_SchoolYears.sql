-- Migration: SchoolYears (07/12/2026, lot 4 etape 15a, mode Ecole)
-- Annee scolaire d'un etablissement : libelle, dates, statut (a venir / active / archivee).
-- Fondation de l'item 15 : notes (13), bulletins et seances se rattachent a une annee.
-- Les GradingPeriods (13a) portent deja le libelle d'annee (colonne SchoolYear) qui correspond
-- a un SchoolYears.Label ; cette table en fait la liste de reference et marque l'annee active.
-- Equivalent EF : Models/Entities/SchoolYear.cs.
--
-- Prerequis : table Institutions, Users ; gen_random_uuid() (PostgreSQL 13+).
-- Idempotent : rejouable sans effet sur une base deja migree.
-- Additif : nouvelle table, aucune donnee existante modifiee.
-- A executer AVANT le deploiement du code.

CREATE TABLE IF NOT EXISTS "SchoolYears" (
    "Id"              SERIAL PRIMARY KEY,
    "PublicId"        UUID NOT NULL DEFAULT gen_random_uuid(),
    "InstitutionId"   INTEGER NOT NULL REFERENCES "Institutions" ("Id") ON DELETE CASCADE,
    "Label"           VARCHAR(9)  NOT NULL,                       -- ex. "2026-2027"
    "StartsOn"        DATE NULL,
    "EndsOn"          DATE NULL,
    "Status"          VARCHAR(20) NOT NULL DEFAULT 'active',      -- 'upcoming' | 'active' | 'archived'
    "CreatedByUserId" INTEGER NOT NULL,
    "CreatedAt"       TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
    "UpdatedAt"       TIMESTAMP WITH TIME ZONE NULL,
    "IsDeleted"       BOOLEAN NOT NULL DEFAULT FALSE
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_SchoolYears_PublicId" ON "SchoolYears" ("PublicId");
-- Pas deux fois le meme libelle d'annee dans un etablissement (hors annees supprimees).
CREATE UNIQUE INDEX IF NOT EXISTS "IX_SchoolYears_Institution_Label"
    ON "SchoolYears" ("InstitutionId", "Label") WHERE "IsDeleted" = FALSE;
-- Au plus une annee active par etablissement.
CREATE UNIQUE INDEX IF NOT EXISTS "IX_SchoolYears_OneActive"
    ON "SchoolYears" ("InstitutionId") WHERE "Status" = 'active' AND "IsDeleted" = FALSE;
