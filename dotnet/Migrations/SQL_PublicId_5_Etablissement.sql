-- Migration: PublicId_5_Etablissement
-- 01/12/2026 : plan UUID, lot 5 (établissements, routes authentifiées). Dote de leur identifiant public
-- "PublicId" (uuid), à côté de la clé entière inchangée : établissements, licences et places, classes du
-- professeur et leurs contenus, affiliations et demandes d'accès professeur-établissement, emplois du temps,
-- cahier de textes, examens blancs, devoirs, bulletins et annonces d'établissement. Les classes d'établissement
-- (StudyGroups, lot 4a) et les comptes (Users, lot 2b-1) sont déjà dotés. Aucune clé étrangère n'est touchée :
-- InstitutionId reste l'entier de rattachement partout. Repose sur winplus_ensure_public_id
-- (SQL_PublicId_0_Socle.sql).
-- Equivalent EF : PublicId + HasPublicId() de chaque entité (ApplicationDbContext).
--
-- Idempotent et additif (une colonne et un index par table, aucune donnée existante modifiée).
-- Verrous : petites tables ; pour la production, voir l'en-tête du socle.

SELECT winplus_ensure_public_id('Institutions');
SELECT winplus_ensure_public_id('InstitutionLicenses');
SELECT winplus_ensure_public_id('InstitutionSeats');
SELECT winplus_ensure_public_id('TeacherClasses');
SELECT winplus_ensure_public_id('TeacherClassContents');
SELECT winplus_ensure_public_id('InstitutionTeacherLinks');
SELECT winplus_ensure_public_id('TeacherStudentAccessRequests');
SELECT winplus_ensure_public_id('ClassTimetableSlots');
SELECT winplus_ensure_public_id('ClassLogbookEntries');
SELECT winplus_ensure_public_id('InstitutionMockExams');
SELECT winplus_ensure_public_id('InstitutionHomework');
SELECT winplus_ensure_public_id('InstitutionBulletins');
SELECT winplus_ensure_public_id('InstitutionAnnouncements');
