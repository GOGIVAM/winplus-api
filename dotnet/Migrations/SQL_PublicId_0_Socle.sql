-- Migration: PublicId_0_Socle
-- 30/11/2026 : socle de la migration des identifiants entiers vers un identifiant public (plan UUID validé
-- par Georges). Ne migre AUCUNE table : pose seulement la fonction réutilisée par chaque lot.
--
-- winplus_ensure_public_id('Table') dote une table d'un identifiant public "PublicId" (uuid) À CÔTÉ de sa clé
-- entière (clé primaire et clés étrangères inchangées) :
--   1. ADD COLUMN IF NOT EXISTS "PublicId" uuid (nullable le temps du remplissage) ;
--   2. remplissage des lignes existantes par gen_random_uuid() (natif depuis PostgreSQL 13, base en 14) ;
--   3. valeur par défaut gen_random_uuid() pour les insertions faites hors de l'application ;
--   4. NOT NULL, posé seulement après le remplissage ;
--   5. index unique "IX_<Table>_PublicId" (nom produit par EF pour HasPublicId(), voir
--      Data/PublicIdModelBuilderExtensions.cs).
-- Equivalent EF : Models/Entities/IHasPublicId.cs.
--
-- Usage dans un lot : un fichier SQL_PublicId_<n>_<Domaine>.sql (n >= 1, trié après ce socle) contenant par
-- exemple :
--     SELECT winplus_ensure_public_id('Subjects');
-- La fonction renvoie le nombre de lignes remplies (0 si la table l'était déjà).
--
-- VERROUS (à prévoir avant les grosses tables : Users, Orders, Messages, QuizAttempts...) : le remplissage,
-- SET NOT NULL et CREATE UNIQUE INDEX (non CONCURRENTLY) bloquent les écritures sur la table le temps de
-- l'opération. Négligeable sur les petites tables (catalogue) ; pour les grosses, deploy.sh appliquant chaque
-- fichier en une transaction (psql -1), CREATE INDEX CONCURRENTLY y est impossible : prévoir une courte fenêtre
-- de maintenance, ou un script séparé hors transaction (remplissage par lots + index CONCURRENTLY).
--
-- Idempotent : rejouable sans effet (fonction remplacée à l'identique ; chaque étape vérifie l'existant).
-- Additif : aucune table, colonne ni donnée existante n'est modifiée par ce fichier.
-- Sûr : une table inconnue lève une erreur explicite (le lot échoue au lieu de passer en silence).

CREATE OR REPLACE FUNCTION winplus_ensure_public_id(p_table text)
RETURNS integer
LANGUAGE plpgsql
AS $$
DECLARE
    filled integer := 0;
    index_name text := 'IX_' || p_table || '_PublicId';
BEGIN
    IF NOT EXISTS (SELECT 1 FROM information_schema.tables
                   WHERE table_schema = current_schema() AND table_name = p_table) THEN
        RAISE EXCEPTION 'winplus_ensure_public_id : table "%" introuvable', p_table;
    END IF;

    EXECUTE format('ALTER TABLE %I ADD COLUMN IF NOT EXISTS "PublicId" uuid', p_table);
    EXECUTE format('UPDATE %I SET "PublicId" = gen_random_uuid() WHERE "PublicId" IS NULL', p_table);
    GET DIAGNOSTICS filled = ROW_COUNT;
    EXECUTE format('ALTER TABLE %I ALTER COLUMN "PublicId" SET DEFAULT gen_random_uuid()', p_table);
    EXECUTE format('ALTER TABLE %I ALTER COLUMN "PublicId" SET NOT NULL', p_table);
    EXECUTE format('CREATE UNIQUE INDEX IF NOT EXISTS %I ON %I ("PublicId")', index_name, p_table);
    RETURN filled;
END;
$$;
