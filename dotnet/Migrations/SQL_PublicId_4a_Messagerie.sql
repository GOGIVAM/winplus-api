-- Migration: PublicId_4a_Messagerie
-- 01/12/2026 : plan UUID, lot 4a (messagerie et groupes, routes authentifiées). Dote de leur identifiant public
-- "PublicId" (uuid), à côté de la clé entière inchangée : messages directs, modèles de message, groupes de
-- messagerie et leurs messages, groupes d'étude. Les conversations restent désignées par le compte de
-- l'interlocuteur (identifiant public des Users, lot 2b-1). Repose sur winplus_ensure_public_id
-- (SQL_PublicId_0_Socle.sql).
-- Equivalent EF : PublicId + HasPublicId() de chaque entité (ApplicationDbContext).
--
-- Idempotent et additif (une colonne et un index par table, aucune donnée existante modifiée).
-- Verrous : DirectMessages et ChatGroupMessages sont les plus grosses tables de ce lot ; pour la production,
-- mesurer leur taille avant et voir l'en-tête du socle.

SELECT winplus_ensure_public_id('DirectMessages');
SELECT winplus_ensure_public_id('MessageTemplates');
SELECT winplus_ensure_public_id('ChatGroups');
SELECT winplus_ensure_public_id('ChatGroupMessages');
SELECT winplus_ensure_public_id('StudyGroups');
