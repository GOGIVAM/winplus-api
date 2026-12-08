-- Lot 4 (mode École, étape 15b) : rôles des enseignants dans une classe.
--   'subject' : professeur d'une matière (Subject) : saisit les notes de cette matière dans la classe.
--   'head'    : professeur principal (un par classe, Subject NULL) : voit toutes les notes, les résultats
--               et les bulletins de la classe, justifie les absences.
-- L'enseignant doit être affilié (InstitutionTeacherLinks accepté) et affecté à la classe (StudyGroupMembers 'teacher') :
-- le serveur le vérifie à chaque accès. Additif et rejouable.

CREATE TABLE IF NOT EXISTS "ClassTeacherRoles" (
    "Id" serial PRIMARY KEY,
    "InstitutionId" integer NOT NULL REFERENCES "Institutions"("Id") ON DELETE CASCADE,
    "StudyGroupId" integer NOT NULL REFERENCES "StudyGroups"("Id") ON DELETE CASCADE,
    "TeacherId" integer NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "Role" character varying(20) NOT NULL,
    "Subject" character varying(100) NULL,
    "CreatedByUserId" integer NOT NULL,
    "CreatedAt" timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT "CK_ClassTeacherRoles_Role" CHECK ("Role" IN ('subject', 'head')),
    CONSTRAINT "CK_ClassTeacherRoles_Subject" CHECK (("Role" = 'head' AND "Subject" IS NULL) OR ("Role" = 'subject' AND "Subject" IS NOT NULL))
);

CREATE INDEX IF NOT EXISTS "IX_ClassTeacherRoles_StudyGroupId" ON "ClassTeacherRoles" ("StudyGroupId");
CREATE INDEX IF NOT EXISTS "IX_ClassTeacherRoles_TeacherId" ON "ClassTeacherRoles" ("TeacherId");
-- Un seul professeur principal par classe ; une matière d'une classe n'a qu'un professeur.
CREATE UNIQUE INDEX IF NOT EXISTS "UX_ClassTeacherRoles_Head" ON "ClassTeacherRoles" ("StudyGroupId") WHERE "Role" = 'head';
CREATE UNIQUE INDEX IF NOT EXISTS "UX_ClassTeacherRoles_Subject" ON "ClassTeacherRoles" ("StudyGroupId", "Subject") WHERE "Role" = 'subject';
