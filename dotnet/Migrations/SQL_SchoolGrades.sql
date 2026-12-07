-- Migration: SchoolGrades (04/12/2026, lot 4 etape 13a, mode Ecole)
-- Notes chiffrees du mode Ecole : periodes de notation (sequences regroupees en trimestres),
-- coefficients par matiere et par classe, et note d'une matiere pour un eleve sur une periode.
-- La moyenne trimestrielle et le rang se CALCULENT a la lecture (non stockes).
-- Equivalents EF : Models/Entities/GradingPeriod.cs, SubjectCoefficient.cs, SequenceGrade.cs.
--
-- Deux arbitrages de Georges (04/12), les deux cas sont supportes :
--   1. Decoupage de l'annee : "GradingPeriods"."StudyGroupId" NULL = periodes par defaut de
--      l'etablissement (ex. 6 sequences / 3 trimestres, officiel francophone) ; renseigne = periodes
--      propres a une classe (ex. une section anglophone en 3 terms). La lecture d'une classe prend
--      ses periodes propres si elles existent, sinon celles de l'etablissement.
--   2. Coefficients : "SubjectCoefficients" porte la valeur EFFECTIVE par classe et par matiere.
--      Elle est PRE-REMPLIE depuis les coefficients officiels par serie (en code, Utils/SchoolCoefficients.cs)
--      puis AJUSTABLE par l'etablissement ; "Source" distingue 'official' (pre-rempli) de 'custom' (modifie).
--
-- Prerequis : tables Institutions, StudyGroups, Users ; gen_random_uuid() (PostgreSQL 13+).
-- Idempotent : rejouable sans effet sur une base deja migree.
-- Additif : nouvelles tables, aucune donnee existante modifiee.
-- CASCADE sur StudyGroupId : sans danger pour l'historique de notes car une classe (StudyGroups)
-- n'est jamais supprimee physiquement (soft-delete via "IsActive", aucun hard-delete dans le code) ;
-- meme choix que SQL_ClassSessions (lot 2).
-- A executer AVANT le deploiement du code.

-- ── Periodes de notation (sequences et trimestres) ───────────────────────────
CREATE TABLE IF NOT EXISTS "GradingPeriods" (
    "Id"              SERIAL PRIMARY KEY,
    "PublicId"        UUID NOT NULL DEFAULT gen_random_uuid(),
    "InstitutionId"   INTEGER NOT NULL REFERENCES "Institutions" ("Id") ON DELETE CASCADE,
    "StudyGroupId"    INTEGER NULL REFERENCES "StudyGroups" ("Id") ON DELETE CASCADE,  -- NULL = defaut etablissement
    "SchoolYear"      VARCHAR(9)  NOT NULL,                       -- ex. "2026-2027"
    "Kind"            VARCHAR(20) NOT NULL,                       -- 'sequence' | 'term'
    "Name"            VARCHAR(100) NOT NULL,                      -- ex. "Sequence 1", "Trimestre 1"
    "Ordinal"         INTEGER NOT NULL DEFAULT 1,                 -- ordre dans l'annee
    "ParentPeriodId"  INTEGER NULL REFERENCES "GradingPeriods" ("Id") ON DELETE SET NULL,  -- une sequence appartient a un trimestre
    "StartsOn"        DATE NULL,
    "EndsOn"          DATE NULL,
    "CreatedByUserId" INTEGER NOT NULL,
    "CreatedAt"       TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
    "UpdatedAt"       TIMESTAMP WITH TIME ZONE NULL,
    "IsDeleted"       BOOLEAN NOT NULL DEFAULT FALSE
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_GradingPeriods_PublicId" ON "GradingPeriods" ("PublicId");
CREATE INDEX IF NOT EXISTS "IX_GradingPeriods_Institution_Year" ON "GradingPeriods" ("InstitutionId", "SchoolYear");
CREATE INDEX IF NOT EXISTS "IX_GradingPeriods_StudyGroupId" ON "GradingPeriods" ("StudyGroupId");
-- Unicite defensive : pas deux periodes identiques (meme perimetre, annee, type, rang).
-- COALESCE(StudyGroupId, 0) traite le defaut etablissement (NULL) comme une valeur unique
-- (sinon deux periodes NULL seraient vues distinctes). Partiel sur IsDeleted pour autoriser
-- la recreation apres suppression logique.
CREATE UNIQUE INDEX IF NOT EXISTS "IX_GradingPeriods_Scope_Year_Kind_Ordinal"
    ON "GradingPeriods" ("InstitutionId", (COALESCE("StudyGroupId", 0)), "SchoolYear", "Kind", "Ordinal")
    WHERE "IsDeleted" = FALSE;

-- ── Coefficients effectifs par classe et par matiere (pre-remplis, ajustables) ──
CREATE TABLE IF NOT EXISTS "SubjectCoefficients" (
    "Id"              SERIAL PRIMARY KEY,
    "PublicId"        UUID NOT NULL DEFAULT gen_random_uuid(),
    "InstitutionId"   INTEGER NOT NULL REFERENCES "Institutions" ("Id") ON DELETE CASCADE,
    "StudyGroupId"    INTEGER NOT NULL REFERENCES "StudyGroups" ("Id") ON DELETE CASCADE,
    "Subject"         VARCHAR(100) NOT NULL,
    "Coefficient"     NUMERIC(4,1) NOT NULL DEFAULT 1,            -- demi-coefficients possibles
    "Source"          VARCHAR(20) NOT NULL DEFAULT 'official',    -- 'official' (pre-rempli) | 'custom' (modifie)
    "CreatedByUserId" INTEGER NOT NULL,
    "CreatedAt"       TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
    "UpdatedAt"       TIMESTAMP WITH TIME ZONE NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_SubjectCoefficients_PublicId" ON "SubjectCoefficients" ("PublicId");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_SubjectCoefficients_Group_Subject" ON "SubjectCoefficients" ("StudyGroupId", "Subject");
CREATE INDEX IF NOT EXISTS "IX_SubjectCoefficients_InstitutionId" ON "SubjectCoefficients" ("InstitutionId");

-- ── Note d'une matiere pour un eleve sur une periode ─────────────────────────
CREATE TABLE IF NOT EXISTS "SequenceGrades" (
    "Id"              SERIAL PRIMARY KEY,
    "PublicId"        UUID NOT NULL DEFAULT gen_random_uuid(),
    "GradingPeriodId" INTEGER NOT NULL REFERENCES "GradingPeriods" ("Id") ON DELETE CASCADE,
    "StudentId"       INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE CASCADE,
    "Subject"         VARCHAR(100) NOT NULL,
    "Score"           NUMERIC(5,2) NULL,                          -- sur 20 ; NULL = pas encore notee
    "GradedByUserId"  INTEGER NOT NULL,
    "CreatedAt"       TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
    "UpdatedAt"       TIMESTAMP WITH TIME ZONE NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_SequenceGrades_PublicId" ON "SequenceGrades" ("PublicId");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_SequenceGrades_Period_Student_Subject" ON "SequenceGrades" ("GradingPeriodId", "StudentId", "Subject");
CREATE INDEX IF NOT EXISTS "IX_SequenceGrades_StudentId" ON "SequenceGrades" ("StudentId");
