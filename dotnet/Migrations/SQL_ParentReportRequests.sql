-- Migration: ParentReportRequests
-- Suivi détaillé de l'enfant par le parent (14/12/2026) : le parent demande un rapport
-- au tuteur qui suit son enfant ; le tuteur y répond par un rapport (ParentReports).
-- Equivalent EF : Models/Entities/ParentReportRequest.cs, Data/ApplicationDbContext.ParentFollow.cs.
--
-- Prérequis : table Users.
-- Idempotent : rejouable sans effet sur une base déjà migrée.
-- Additif : aucune colonne retirée ni renommée, aucune donnée existante modifiée.

CREATE TABLE IF NOT EXISTS "ParentReportRequests" (
    "Id"            SERIAL        PRIMARY KEY,
    "ParentId"      INTEGER       NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "ChildId"       INTEGER       NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "TutorUserId"   INTEGER       NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "Message"       VARCHAR(1000) NULL,
    "Status"        VARCHAR(20)   NOT NULL DEFAULT 'pending',
    "CreatedAt"     TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
    "AnsweredAt"    TIMESTAMP WITH TIME ZONE NULL,
    "ReportId"      INTEGER       NULL,
    "DeclineReason" VARCHAR(500)  NULL
);
CREATE INDEX IF NOT EXISTS "IX_ParentReportRequests_TutorUserId_Status" ON "ParentReportRequests"("TutorUserId", "Status");
CREATE INDEX IF NOT EXISTS "IX_ParentReportRequests_ParentId_ChildId" ON "ParentReportRequests"("ParentId", "ChildId");
