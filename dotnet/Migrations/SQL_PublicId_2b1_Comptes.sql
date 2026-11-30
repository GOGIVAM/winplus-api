-- Migration: PublicId_2b1_Comptes
-- 30/11/2026 : plan UUID, lot 2b-1 (comptes). Dote les comptes (Users) de leur identifiant public "PublicId"
-- (uuid) à côté de la clé entière, inchangée comme toutes les clés étrangères qui y pointent ; le jeton
-- d'authentification garde l'identifiant entier. Repose sur winplus_ensure_public_id (SQL_PublicId_0_Socle.sql).
-- Equivalent EF : User.PublicId + HasPublicId() (ApplicationDbContext).
--
-- Idempotent et additif (une colonne et un index, aucune donnée existante modifiée).
-- Verrous : quelques dizaines de comptes en intégration ; pour la production, voir l'en-tête du socle
-- (nombre de comptes à mesurer avant le passage en production).

SELECT winplus_ensure_public_id('Users');
