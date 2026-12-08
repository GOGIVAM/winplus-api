-- Lot 4 (mode École, étapes 13c/d/e) : publication des résultats (moyennes, rang, bulletin) d'une classe.
-- Les moyennes et les rangs se calculent à la lecture depuis SequenceGrades et SubjectCoefficients (SQL_SchoolGrades) :
-- rien n'est stocké, sauf le fait qu'une classe a publié une période.
-- Avant publication, l'élève et ses parents voient leurs notes, mais ni moyenne générale, ni rang, ni bulletin PDF.
-- GradingPeriodId NULL = bilan annuel de SchoolYear. Additif et rejouable.

CREATE TABLE IF NOT EXISTS "SchoolReportPublications" (
    "Id" serial PRIMARY KEY,
    "InstitutionId" integer NOT NULL REFERENCES "Institutions"("Id") ON DELETE CASCADE,
    "StudyGroupId" integer NOT NULL REFERENCES "StudyGroups"("Id") ON DELETE CASCADE,
    "SchoolYear" character varying(9) NOT NULL,
    "GradingPeriodId" integer NULL REFERENCES "GradingPeriods"("Id") ON DELETE CASCADE,
    "PublishedByUserId" integer NOT NULL,
    "PublishedAt" timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS "IX_SchoolReportPublications_StudyGroupId_SchoolYear"
    ON "SchoolReportPublications" ("StudyGroupId", "SchoolYear");

-- Une seule publication par classe, année et période (le bilan annuel compte comme la période 0).
CREATE UNIQUE INDEX IF NOT EXISTS "UX_SchoolReportPublications_Group_Year_Period"
    ON "SchoolReportPublications" ("StudyGroupId", "SchoolYear", COALESCE("GradingPeriodId", 0));
