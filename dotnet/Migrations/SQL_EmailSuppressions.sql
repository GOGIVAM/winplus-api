-- Migration: EmailSuppressions (01/01/2027)
--   * adresses auxquelles WinPlus n'écrit plus (erreur définitive ou plainte) ;
--   * newsletter décochée par défaut pour les préférences créées ensuite.
-- Équivalent EF : Models/Entities/EmailSuppression.cs, UserNotificationSettings.cs.
-- Idempotent, additif : aucune préférence déjà enregistrée n'est modifiée.
CREATE TABLE IF NOT EXISTS "EmailSuppressions" (
    "Id"        SERIAL       PRIMARY KEY,
    "Email"     VARCHAR(256) NOT NULL,
    "Reason"    VARCHAR(20)  NOT NULL DEFAULT 'bounce',
    "Provider"  VARCHAR(20)  NOT NULL DEFAULT '',
    "CreatedAt" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_EmailSuppressions_Email" ON "EmailSuppressions"("Email");

ALTER TABLE "UserNotificationSettings" ALTER COLUMN "Newsletters" SET DEFAULT FALSE;
