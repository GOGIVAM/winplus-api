-- Migration: PlanEntitlements_WinAiGaps
-- 30/11/2026 : correction d'un trou de droits WinAI revele par l'audit des cles par plan (demande Georges).
-- La cle "ai.feature.attachments" (pieces jointes WinAI) n'etait definie que pour les plans ELEVE (student) ;
-- les plans PARENT et ENSEIGNANT ne l'avaient pas -> valeur par defaut "false" -> pieces jointes bloquees pour
-- tous les parents et enseignants, meme payants. De plus le plan parent "Basique" n'avait pas "ai.feature.flashcards"
-- alors que les autres plans parents payants l'ont.
--
-- Decision produit (Georges) : les fonctions WinAI sont activees sur les plans PAYANTS, pas sur les gratuits.
-- Ce script n'ajoute donc "true" qu'aux plans payants (Name <> 'Gratuit') des publics parent/enseignant.
-- Les quotas (ai.sources.max_files/max_mb du plan Basique, catalog.preview_pages) sont des valeurs produit
-- distinctes, traitees separement, pas ici.
--
-- Cible par NOM de plan et AUDIENCE (jamais par identifiant de version) : les identifiants de version different
-- entre l'integration et la production, le ciblage logique garantit le meme effet partout.
-- Idempotent : NOT EXISTS sur (version, cle). Additif : aucune valeur existante modifiee.

-- 1. Pieces jointes WinAI : plans PAYANTS parent et enseignant.
INSERT INTO "PlanEntitlements" ("PlanVersionId", "Key", "Value")
SELECT pv."Id", 'ai.feature.attachments', 'true'
FROM "PlanVersions" pv
JOIN "PricingPlans" p ON p."Id" = pv."PricingPlanId"
WHERE pv."Status" = 'published'
  AND p."Audience" IN ('parent', 'teacher')
  AND p."Name" <> 'Gratuit'
  AND NOT EXISTS (
        SELECT 1 FROM "PlanEntitlements" e
        WHERE e."PlanVersionId" = pv."Id" AND e."Key" = 'ai.feature.attachments');

-- 2. Fiches recto verso : plan parent payant "Basique" (aligne sur les autres plans parents payants).
INSERT INTO "PlanEntitlements" ("PlanVersionId", "Key", "Value")
SELECT pv."Id", 'ai.feature.flashcards', 'true'
FROM "PlanVersions" pv
JOIN "PricingPlans" p ON p."Id" = pv."PricingPlanId"
WHERE pv."Status" = 'published'
  AND p."Audience" = 'parent'
  AND p."Name" = 'Basique'
  AND NOT EXISTS (
        SELECT 1 FROM "PlanEntitlements" e
        WHERE e."PlanVersionId" = pv."Id" AND e."Key" = 'ai.feature.flashcards');
