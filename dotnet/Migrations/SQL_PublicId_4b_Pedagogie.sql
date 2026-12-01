-- Migration: PublicId_4b_Pedagogie
-- 01/12/2026 : plan UUID, lot 4b (pédagogie, routes authentifiées). Dote de leur identifiant public "PublicId"
-- (uuid), à côté de la clé entière inchangée : devoirs, séances (cours en direct), créneaux et rendez-vous
-- parent-professeur, enregistrements de visio. Les professeurs des créneaux restent désignés par leur compte
-- (identifiant public des Users, lot 2b-1). Repose sur winplus_ensure_public_id (SQL_PublicId_0_Socle.sql).
-- Equivalent EF : PublicId + HasPublicId() de chaque entité (ApplicationDbContext).
--
-- Idempotent et additif (une colonne et un index par table, aucune donnée existante modifiée).
-- Verrous : petites tables ; pour la production, voir l'en-tête du socle.

SELECT winplus_ensure_public_id('Assignments');
SELECT winplus_ensure_public_id('Sessions');
SELECT winplus_ensure_public_id('TeacherMeetingSlots');
SELECT winplus_ensure_public_id('ParentTeacherMeetings');
SELECT winplus_ensure_public_id('VisioEnregistrements');
