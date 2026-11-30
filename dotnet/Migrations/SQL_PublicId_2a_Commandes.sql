-- Migration: PublicId_2a_Commandes
-- 30/11/2026 : plan UUID, lot 2a (commandes et paiements). Dote les commandes (Orders) et les paiements
-- (Payments) de leur identifiant public "PublicId" (uuid) à côté de la clé entière, inchangée, comme les clés
-- étrangères et les références NotchPay. Repose sur winplus_ensure_public_id (SQL_PublicId_0_Socle.sql).
-- Equivalent EF : Order.PublicId, Payment.PublicId + HasPublicId() (ApplicationDbContext).
--
-- Idempotent et additif (une colonne et un index par table, aucune donnée existante modifiée).
-- Verrous : quelques centaines de lignes en intégration ; pour la production, voir l'en-tête du socle
-- (nombre de lignes à mesurer avant le passage en production, fenêtre courte ou script hors transaction).

SELECT winplus_ensure_public_id('Orders');
SELECT winplus_ensure_public_id('Payments');
