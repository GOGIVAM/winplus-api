-- Migration: PublicId_3a_TutoratPublic
-- 01/12/2026 : plan UUID, lot 3a (tutorat public, forum, avis). Dote de leur identifiant public "PublicId"
-- (uuid), à côté de la clé entière inchangée : fils et réponses du forum, avis sur les épreuves, avis sur les
-- tuteurs. Les fiches tuteur publiques utilisent l'identifiant public du profil tuteur (TutorProfiles, lot 3b),
-- l'ancien entier (compte du tuteur) restant accepté. Repose sur winplus_ensure_public_id
-- (SQL_PublicId_0_Socle.sql).
-- Equivalent EF : PublicId + HasPublicId() de chaque entité (ApplicationDbContext).
--
-- Idempotent et additif (une colonne et un index par table, aucune donnée existante modifiée).
-- Verrous : tables moyennes ; pour la production, voir l'en-tête du socle.

SELECT winplus_ensure_public_id('ForumThreads');
SELECT winplus_ensure_public_id('ForumPosts');
SELECT winplus_ensure_public_id('Reviews');
SELECT winplus_ensure_public_id('TutorReviews');
