-- Migration: PublicId_1_Catalogue
-- 30/11/2026 : plan UUID, lot 1 (catalogue public). Dote les épreuves (Subjects) et les examens (Exams) de leur
-- identifiant public "PublicId" (uuid) à côté de la clé entière, inchangée, comme les clés étrangères.
-- Repose sur winplus_ensure_public_id (SQL_PublicId_0_Socle.sql, trié avant ce fichier).
-- Equivalent EF : Subject.PublicId, Exam.PublicId + HasPublicId() (ApplicationDbContext).
--
-- Idempotent : rejouable sans effet (les lignes déjà dotées ne sont pas touchées).
-- Additif : une colonne et un index par table, aucune donnée existante modifiée.
-- Verrous : tables du catalogue, petites ; le remplissage est bref.

SELECT winplus_ensure_public_id('Subjects');
SELECT winplus_ensure_public_id('Exams');

-- Slug décoratif des épreuves (demande SEO de frontend-8f) : adresse publique /subject/<slug>-<publicId>.
-- Calculé depuis le titre, même règle que Utils/Slugs.cs (minuscules, sans accents, tirets, 80 caractères au
-- plus) ; ensuite tenu à jour par l'application (ApplicationDbContext, figé dès la publication).
ALTER TABLE "Subjects" ADD COLUMN IF NOT EXISTS "Slug" varchar(90) NULL;
UPDATE "Subjects"
SET "Slug" = trim(both '-' from left(
        trim(both '-' from regexp_replace(
            translate(replace(replace(replace(lower("Title"), 'œ', 'oe'), 'æ', 'ae'), 'ß', 'ss'),
                      'àâäáãåçéèêëíìîïñóòôöõúùûüýÿ',
                      'aaaaaaceeeeiiiinooooouuuuyy'),
            '[^a-z0-9]+', '-', 'g')),
        80))
WHERE "Slug" IS NULL;
