-- Migration: PrepaFees (07/12/2026, lot 3 étape 12)
-- Frais de session de prépa : échéancier en une ou plusieurs tranches datées, paiements des candidats (en ligne
-- par Mobile Money NotchPay, crédités au portefeuille de l'établissement sans commission, ou notés hors ligne),
-- sorties des frais encaissés (retrait de l'établissement, remboursement d'un paiement en ligne) et rappels
-- d'échéance déjà envoyés.
-- Equivalent EF : Models/Entities/PrepaFee.cs, Data/ApplicationDbContext.PrepaFees.cs.
--
-- Prérequis : tables Institutions, StudyGroups, Users, Withdrawals ; gen_random_uuid() (PostgreSQL 13+).
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : cinq nouvelles tables, aucune donnée existante modifiée.
-- À exécuter AVANT le déploiement du code.

CREATE TABLE IF NOT EXISTS "PrepaFeeSchedules" (
    "Id"            SERIAL PRIMARY KEY,
    "InstitutionId" INTEGER NOT NULL REFERENCES "Institutions" ("Id") ON DELETE CASCADE,
    "GroupId"       INTEGER NOT NULL REFERENCES "StudyGroups" ("Id") ON DELETE CASCADE,
    "CreatedAt"     TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
    "UpdatedAt"     TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_PrepaFeeSchedules_GroupId" ON "PrepaFeeSchedules" ("GroupId");
CREATE INDEX IF NOT EXISTS "IX_PrepaFeeSchedules_InstitutionId" ON "PrepaFeeSchedules" ("InstitutionId");

CREATE TABLE IF NOT EXISTS "PrepaFeeInstallments" (
    "Id"         SERIAL PRIMARY KEY,
    "ScheduleId" INTEGER NOT NULL REFERENCES "PrepaFeeSchedules" ("Id") ON DELETE CASCADE,
    "Label"      VARCHAR(100) NOT NULL,
    "AmountXaf"  NUMERIC(12,0) NOT NULL,
    "DueDate"    TIMESTAMP WITH TIME ZONE NOT NULL,
    "SortOrder"  INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS "IX_PrepaFeeInstallments_ScheduleId" ON "PrepaFeeInstallments" ("ScheduleId");

-- Paiements : pas de suppression en cascade depuis l'échéancier (trace de l'argent reçu conservée).
CREATE TABLE IF NOT EXISTS "PrepaFeePayments" (
    "Id"                 SERIAL PRIMARY KEY,
    "PublicId"           UUID NOT NULL DEFAULT gen_random_uuid(),
    "InstitutionId"      INTEGER NOT NULL REFERENCES "Institutions" ("Id"),
    "ScheduleId"         INTEGER NOT NULL,
    "GroupId"            INTEGER NOT NULL,
    "StudentId"          INTEGER NOT NULL REFERENCES "Users" ("Id"),
    "AmountXaf"          NUMERIC(12,0) NOT NULL,
    "Method"             VARCHAR(20) NOT NULL,
    "Status"             VARCHAR(20) NOT NULL,
    "PayerUserId"        INTEGER NULL,
    "Phone"              VARCHAR(20) NULL,
    "NotchpayReference"  VARCHAR(100) NULL,
    "Note"               VARCHAR(300) NULL,
    "RecordedByUserId"   INTEGER NULL,
    "PaidAt"             TIMESTAMP WITH TIME ZONE NULL,
    "CreatedAt"          TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
    "RefundWithdrawalId" INTEGER NULL,
    "RefundedAt"         TIMESTAMP WITH TIME ZONE NULL,
    "RefundReason"       VARCHAR(300) NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_PrepaFeePayments_PublicId" ON "PrepaFeePayments" ("PublicId");
CREATE INDEX IF NOT EXISTS "IX_PrepaFeePayments_InstitutionId" ON "PrepaFeePayments" ("InstitutionId");
CREATE INDEX IF NOT EXISTS "IX_PrepaFeePayments_ScheduleId_StudentId" ON "PrepaFeePayments" ("ScheduleId", "StudentId");
CREATE INDEX IF NOT EXISTS "IX_PrepaFeePayments_NotchpayReference" ON "PrepaFeePayments" ("NotchpayReference");

CREATE TABLE IF NOT EXISTS "PrepaFeePayouts" (
    "Id"                SERIAL PRIMARY KEY,
    "InstitutionId"     INTEGER NOT NULL REFERENCES "Institutions" ("Id"),
    "WithdrawalId"      INTEGER NOT NULL REFERENCES "Withdrawals" ("Id"),
    "Kind"              VARCHAR(10) NOT NULL,
    "PaymentId"         INTEGER NULL,
    "AmountXaf"         NUMERIC(12,0) NOT NULL,
    "RequestedByUserId" INTEGER NOT NULL,
    "CreatedAt"         TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_PrepaFeePayouts_WithdrawalId" ON "PrepaFeePayouts" ("WithdrawalId");
CREATE INDEX IF NOT EXISTS "IX_PrepaFeePayouts_InstitutionId" ON "PrepaFeePayouts" ("InstitutionId");

CREATE TABLE IF NOT EXISTS "PrepaFeeReminders" (
    "Id"            SERIAL PRIMARY KEY,
    "InstallmentId" INTEGER NOT NULL REFERENCES "PrepaFeeInstallments" ("Id") ON DELETE CASCADE,
    "StudentId"     INTEGER NOT NULL,
    "Kind"          VARCHAR(10) NOT NULL,
    "SentAt"        TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_PrepaFeeReminders_InstallmentId_StudentId_Kind" ON "PrepaFeeReminders" ("InstallmentId", "StudentId", "Kind");
