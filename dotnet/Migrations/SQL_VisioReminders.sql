-- Migration: VisioReminders
-- Lot C.1 de la visio WinPlus (20/12/2026) : rappel 15 minutes avant une séance en visio
-- (tutorat en ligne, séance en direct, rendez-vous parent-professeur, entretien de vérification).
--   * VisioReminders : un rappel envoyé par séance, destinataire et heure de début ; garde l'envoi unique
--                      après un redémarrage du serveur ; une séance déplacée est rappelée de nouveau.
-- Type = 'seance' | 'tutorat' | 'rdv' | 'entretien' ; RefId = Id dans la table de la séance.
-- Equivalent EF : Models/Entities/Visio.cs (VisioReminder), Data/ApplicationDbContext.Visio.cs.
--
-- Prérequis : aucun (pas de clé étrangère : la ligne ne sert qu'à l'idempotence).
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : nouvelle table seulement, aucune donnée existante modifiée.
-- À exécuter AVANT le déploiement du code.

CREATE TABLE IF NOT EXISTS "VisioReminders" (
    "Id"       SERIAL      PRIMARY KEY,
    "Type"     VARCHAR(10) NOT NULL,
    "RefId"    INTEGER     NOT NULL,
    "UserId"   INTEGER     NOT NULL,
    "StartsAt" TIMESTAMP WITH TIME ZONE NOT NULL,
    "SentAt"   TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
);
CREATE UNIQUE INDEX IF NOT EXISTS "UX_VisioReminders_Type_RefId_UserId_StartsAt"
    ON "VisioReminders"("Type", "RefId", "UserId", "StartsAt");
