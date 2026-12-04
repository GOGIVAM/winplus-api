-- Migration: RetraitAnnoncesDemo (04/12/2026)
-- Retire les annonces de démonstration saisies le 18/02/2026 lors de la mise en place de la plateforme
-- (« Nouveaux cours informatiques disponibles », « Promotion de février - 20% sur tous les cours » avec le code
-- FEVRIER2026, « Maintenance prévue le 22 février », « Sessions de révision pour le Bac 2026/2027 » et le
-- « Bienvenue sur WinPlus ! » qui annonçait « plus de 30 cours »). Sans date d'expiration, elles apparaissaient
-- encore dans les notifications de chaque nouvel élève, comme des annonces de test vieilles de 290 jours.
--
-- Les annonces sont seulement marquées supprimées (IsDeleted, filtre global de l'API) : rien n'est effacé, une
-- annonce peut être rétablie en remettant IsDeleted à false. Seules les lignes créées par la saisie de démonstration
-- (CreatedAt du 18/02/2026) sont visées : une annonce publiée depuis la console admin n'est jamais touchée.
-- La notification « Promotion spéciale » (code FEVRIER2026) de la même saisie est supprimée.
--
-- Prérequis : tables Announcements et Notifications.
-- Idempotent : rejouable sans effet sur une base déjà nettoyée.
-- Indépendant du code : à exécuter sur l'intégration puis sur la production, quand on veut.

BEGIN;

UPDATE "Announcements"
SET "IsDeleted" = TRUE,
    "IsPublished" = FALSE,
    "UpdatedAt" = NOW()
WHERE "IsDeleted" = FALSE
  AND "CreatedAt"::date = DATE '2026-02-18'
  AND "Title" IN (
      'Bienvenue sur WinPlus !',
      'Nouveaux cours informatiques disponibles',
      'Promotion de février - 20% sur tous les cours',
      'Maintenance prévue le 22 février',
      'Sessions de révision pour le Bac 2026',
      'Sessions de révision pour le Bac 2027'
  );

DELETE FROM "Notifications"
WHERE "Title" = 'Promotion spéciale'
  AND "Message" LIKE '%FEVRIER2026%'
  AND "CreatedAt" < TIMESTAMPTZ '2026-03-01 00:00:00+00';

-- Contrôle : annonces encore visibles par les utilisateurs.
SELECT "Id", "Title", "PublishedAt", "ExpiresAt"
FROM "Announcements"
WHERE "IsDeleted" = FALSE AND "IsPublished" = TRUE
ORDER BY "PublishedAt" DESC;

COMMIT;
