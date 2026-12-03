-- Migration: InstitutionInvites (03/12/2026)
-- Invitations nominatives d'élèves par leur établissement (étape 1.2 du chantier des trois modes) : l'import
-- crée un code personnel pour chaque élève sans compte WinPlus ; l'élève puis son parent le saisissent après
-- avoir créé leur compte. Equivalent EF : Models/Entities/InstitutionInvite.cs.
--
-- Prérequis : tables Institutions et Users ; fonction gen_random_uuid() (PostgreSQL 13+).
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : nouvelle table, aucune donnée existante modifiée.
-- À exécuter AVANT le déploiement du code.

CREATE TABLE IF NOT EXISTS "InstitutionInvites" (
    "Id"               SERIAL PRIMARY KEY,
    "PublicId"         UUID NOT NULL DEFAULT gen_random_uuid(),
    "InstitutionId"    INTEGER NOT NULL REFERENCES "Institutions" ("Id") ON DELETE CASCADE,
    "Code"             VARCHAR(16)  NOT NULL,
    "StudentName"      VARCHAR(150) NOT NULL,
    "Level"            VARCHAR(100) NULL,
    "GroupName"        VARCHAR(150) NULL,
    "Matricule"        VARCHAR(50)  NULL,
    "ParentName"       VARCHAR(150) NULL,
    "ParentPhone"      VARCHAR(30)  NULL,
    "StudentUserId"    INTEGER NULL REFERENCES "Users" ("Id") ON DELETE SET NULL,
    "StudentClaimedAt" TIMESTAMP WITH TIME ZONE NULL,
    "ParentUserId"     INTEGER NULL REFERENCES "Users" ("Id") ON DELETE SET NULL,
    "ParentClaimedAt"  TIMESTAMP WITH TIME ZONE NULL,
    "CreatedByUserId"  INTEGER NOT NULL,
    "CreatedAt"        TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
    "IsActive"         BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE UNIQUE INDEX IF NOT EXISTS "IX_InstitutionInvites_Code" ON "InstitutionInvites" ("Code");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_InstitutionInvites_PublicId" ON "InstitutionInvites" ("PublicId");
CREATE INDEX IF NOT EXISTS "IX_InstitutionInvites_InstitutionId" ON "InstitutionInvites" ("InstitutionId");
