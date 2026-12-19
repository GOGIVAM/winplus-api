-- Migration: UserCookieConsent
-- Choix sur les cookies garde sur le compte (19/12/2026), refus compris, pour ne plus
-- redemander a chaque visite quand le navigateur a efface sa memoire.
-- Equivalent EF : Models/Entities/User.cs (CookieConsentAnalytics, CookieConsentAds, CookieConsentAt).
--
-- Prerequis : table Users.
-- Idempotent : rejouable sans effet sur une base deja migree.
-- Additif : trois colonnes nullables, aucune donnee existante modifiee.

ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "CookieConsentAnalytics" boolean NULL;
ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "CookieConsentAds" boolean NULL;
ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "CookieConsentAt" timestamp with time zone NULL;
