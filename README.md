# Finama – API

API de Finama, le logiciel de gestion en ligne pour les PME d'Afrique de l'Ouest : comptabilité SYSCOHADA, facturation, caisse et stock, dépenses.

L'interface web est dans un dépôt séparé : **FINAMA.PME.WEB** (Blazor WebAssembly). Les deux projets se développent et se déploient ensemble.

| | |
|---|---|
| Langage | C# / .NET 9 (ASP.NET Core) |
| Base de données | SQL Server (Entity Framework Core 9) |
| Authentification | JWT (jeton d'accès + jeton de rafraîchissement) |
| PDF / Excel | QuestPDF, ClosedXML |
| E-mails | Resend (API) ou SMTP |
| Production | `https://api.finamaweb.com` (serveur Linux) |

---

## 1. Organisation du code

```
Finama.slnx
├── Finama.API              Contrôleurs, démarrage (Program.cs), sécurité, exports, imports, traductions de l'API
├── Finama.Core             Entités, DTO, validations : aucun accès à la base
├── Finama.Infrastructure   AppDbContext (comptabilité), migrations, seeds, services métier
├── Finama.Commerce         Module Commerce (caisse, stock, magasins) : CommerceDbContext et ses migrations
└── deploy/
    ├── deploiement/        Script de mise en production (réservé au responsable)
    └── sauvegarde/         Sauvegardes de la base (voir LISEZMOI.md)
```

Points à connaître avant de toucher au code :

- **Multi-entreprise (« structures »)**. Chaque donnée porte un `TenantId`. Le contexte EF filtre automatiquement chaque requête sur la structure de l'utilisateur connecté (et masque les lignes supprimées). Ne jamais contourner ce filtre (`IgnoreQueryFilters`) sans raison précise.
- **Deux bases logiques, un seul serveur** : `AppDbContext` (comptabilité, utilisateurs, abonnements) et `CommerceDbContext` (commerce). Chacun a ses propres migrations.
- **Migrations appliquées au démarrage** : l'API exécute `MigrateAsync` sur les deux contextes, puis le seed (pays, plan comptable OHADA…). Il n'y a rien à lancer à la main après un déploiement.
- **Rôles et droits** : `SuperAdmin` (équipe Finama), `AdminTenant` (gérant), `Comptable`, collaborateurs avec permissions fines. Les politiques sont déclarées dans la classe `Policies` (fin de `Program.cs`) et `Finama.API/Securite/PermissionPolicies.cs`.
- **Langues** : l'interface est en français et en anglais. Les messages de l'API envoyés à l'utilisateur sont traduits dans `Finama.API/Localisation/TextesEn.cs`.
- **Abonnement** : certaines fonctions sont réservées aux abonnés payants (`EstPayantAsync`). Pendant l'essai, tout est ouvert.

## 2. Installer le projet en local

### Prérequis

- .NET SDK 9
- SQL Server Express (ou Developer) en local
- Visual Studio 2022 ou VS Code
- L'outil EF Core : `dotnet tool restore` (déclaré dans `Finama.API/dotnet-tools.json`)

### Configuration

1. Copiez `.env.example` en `.env` à la racine du dépôt. Le fichier `.env` n'est **jamais** commité.
2. Renseignez au minimum :
   - `ASPNETCORE_ENVIRONMENT=Development`
   - `ConnectionStrings__DefaultConnection` : votre SQL Server local, par exemple
     `Server=.\SQLEXPRESS;Database=DB_FINAMA;Trusted_Connection=True;TrustServerCertificate=True;`
   - `Jwt__SecretKey` : une longue chaîne aléatoire (au moins 64 caractères)
   - les réglages e-mail si vous testez l'envoi (sinon laissez vide)
3. Demandez au responsable du projet les clés de test dont vous avez besoin. Ne réutilisez jamais une clé de production.

### Lancer l'API

```powershell
cd Finama.API
dotnet run
```

Au premier démarrage, la base est créée et remplie (migrations + seed). Swagger est disponible en développement sur `/swagger`.

Pour tester avec l'interface web, lancez l'API sur `http://localhost:5046` et suivez le README du dépôt web.

## 3. Modifier la base de données

Toute modification d'entité passe par une migration, dans le bon contexte :

```powershell
# Comptabilité, utilisateurs, abonnements
dotnet ef migrations add NomDeLaMigration -p Finama.Infrastructure -s Finama.API -c AppDbContext

# Commerce
dotnet ef migrations add NomDeLaMigration -p Finama.Commerce -s Finama.API -c CommerceDbContext
```

Relisez toujours la migration générée avant de la commiter : une colonne renommée peut être générée comme « supprimer + recréer », ce qui efface les données en production.

## 4. Façon de travailler

- **Branches** : partez de la branche de travail en cours (demandez laquelle), créez une branche `feature/...` ou `fix/...`, puis ouvrez une Pull Request. On ne pousse pas directement sur `main`.
- **Le web et l'API vont ensemble** : si un DTO ou une route change, la modification correspondante doit être faite dans le dépôt web, sur une branche du même nom.
- **Commits** : messages en français, qui disent ce qui change pour l'utilisateur.
- **Compilation** : vérifiez `dotnet build -c Release` avant de pousser.
- **Données de test** : travaillez sur votre base locale, avec des noms fictifs. N'utilisez jamais les données d'un client, même pour un exemple.

## 5. Sécurité : à ne jamais faire

- Commiter `.env`, un mot de passe, une clé d'API ou une chaîne de connexion réelle.
- Se connecter à la base de production depuis un poste de développement.
- Désactiver le filtre par `TenantId` ou les contrôles de droits pour « aller plus vite ».

Si un secret a été poussé par erreur, prévenez immédiatement le responsable : la clé doit être changée, la supprimer du dépôt ne suffit pas.

## 6. Mise en production

Le déploiement de l'API et du web se fait en une seule fois avec `deploy/deploiement/deployer.ps1`. Il est réservé au responsable du projet : il demande l'accès au serveur, sauvegarde la base avant la mise à jour, puis vérifie `/health`.

## Contact

Pour toute question (accès, clés de test, branche de travail) : le propriétaire du dépôt sur GitHub.
