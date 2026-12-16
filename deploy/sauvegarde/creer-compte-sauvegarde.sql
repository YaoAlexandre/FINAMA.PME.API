-- Compte SQL dédié aux sauvegardes : il peut sauvegarder et vérifier les fichiers, rien d'autre sur les données.
-- Lancé avec sa, le mot de passe est passé par la variable sqlcmd MDP (voir LISEZMOI.md, étape 3).

USE master;
IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'sauvegarde')
    CREATE LOGIN [sauvegarde] WITH PASSWORD = N'$(MDP)', CHECK_POLICY = ON, DEFAULT_DATABASE = master;
ELSE
    ALTER LOGIN [sauvegarde] WITH PASSWORD = N'$(MDP)';
GO

-- RESTORE VERIFYONLY demande la permission CREATE DATABASE
USE master;
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'sauvegarde')
    CREATE USER [sauvegarde] FOR LOGIN [sauvegarde];
GRANT CREATE DATABASE TO [sauvegarde];
GO

USE [db_finama];
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'sauvegarde')
    CREATE USER [sauvegarde] FOR LOGIN [sauvegarde];
ALTER ROLE db_backupoperator ADD MEMBER [sauvegarde];
GO

PRINT N'Compte sauvegarde prêt.';
