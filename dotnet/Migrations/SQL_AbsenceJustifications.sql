-- Lot 4 (mode École, étape 14) : justification a posteriori d'une absence.
-- S'appuie sur l'appel du lot 2 (table ClassAttendance de SQL_ClassSessions).
-- Additif et rejouable : trois colonnes nullables sur ClassAttendance.
--   JustifiedAt          : date de justification de l'absence (NULL = non justifiée).
--   JustificationReason  : motif saisi par l'établissement (facultatif).
--   JustifiedByUserId    : auteur de la justification.
-- Le registre des absences compte comme « justifiée » un statut 'excused'
-- (justifié à l'appel) OU une ligne 'absent' dont JustifiedAt est renseigné.

ALTER TABLE "ClassAttendance" ADD COLUMN IF NOT EXISTS "JustifiedAt" timestamptz NULL;
ALTER TABLE "ClassAttendance" ADD COLUMN IF NOT EXISTS "JustificationReason" character varying(300) NULL;
ALTER TABLE "ClassAttendance" ADD COLUMN IF NOT EXISTS "JustifiedByUserId" integer NULL;
