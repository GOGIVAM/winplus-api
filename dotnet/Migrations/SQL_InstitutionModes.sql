-- Migration: InstitutionModes (03/12/2026)
-- Trois modes d'établissement (école, prépa, groupe de tutorat) et inscription autonome :
--   * Mode            : ecole | prepa | tutorat (null = déduit du type, voir Utils/InstitutionModes.cs) ;
--   * VerifiedAt      : date de vérification par l'équipe WinPlus (null = créé par son compte, pas encore vérifié) ;
--   * CreatedByUserId : compte qui a créé l'établissement par l'inscription autonome.
-- Equivalent EF : Models/Entities/Institution.cs.
--
-- Les établissements existants ont tous été créés par l'équipe : ils sont marqués vérifiés à leur date de
-- création, et leur mode est déduit du type (centre_concours = prepa, sinon ecole).
--
-- Prérequis : table Institutions.
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : colonnes nullables ajoutées ; seules les colonnes nouvelles sont remplies.
-- À exécuter AVANT le déploiement du code.

ALTER TABLE "Institutions" ADD COLUMN IF NOT EXISTS "Mode"            VARCHAR(20) NULL;
ALTER TABLE "Institutions" ADD COLUMN IF NOT EXISTS "VerifiedAt"      TIMESTAMP WITH TIME ZONE NULL;
ALTER TABLE "Institutions" ADD COLUMN IF NOT EXISTS "CreatedByUserId" INTEGER NULL;

UPDATE "Institutions"
   SET "Mode" = CASE WHEN "Type" = 'centre_concours' THEN 'prepa' ELSE 'ecole' END
 WHERE "Mode" IS NULL;

UPDATE "Institutions"
   SET "VerifiedAt" = "CreatedAt"
 WHERE "VerifiedAt" IS NULL AND "CreatedByUserId" IS NULL;
