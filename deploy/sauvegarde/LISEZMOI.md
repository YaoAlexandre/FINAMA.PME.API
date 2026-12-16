# Sauvegardes automatiques SQL Server (serveur de production)

Base sauvegardée : `db_finama` (pour en ajouter une autre : `BASES` dans `/etc/sauvegarde-sql.conf`, et le compte `sauvegarde` dans cette base).

| Quand | Type | Gardé sur le serveur | Gardé hors du serveur |
|---|---|---|---|
| Chaque nuit à 2 h | Complète | 7 jours | 14 jours (+ chaque dimanche 35 jours, chaque 1er du mois 1 an) |
| 8 h, 12 h, 16 h, 20 h | Différentielle (ce qui a changé depuis la nuit) | 7 jours | 14 jours |

Au pire, on perd 4 heures de travail. Chaque fichier est vérifié, puis compressé.

Les photos des articles et les justificatifs sont stockés dans la base : sauvegarder la base suffit.

---

## 1. Envoyer les fichiers sur le serveur

Depuis le PC, dans PowerShell :

```powershell
scp D:\source\repos\Finama\deploy\sauvegarde\sauvegarde-sql.sh D:\source\repos\Finama\deploy\sauvegarde\sauvegarde-sql.conf.exemple D:\source\repos\Finama\deploy\sauvegarde\creer-compte-sauvegarde.sql D:\source\repos\Finama\deploy\sauvegarde\sauvegarde-sql.cron root@162.246.19.12:/tmp/
```

Puis, sur le serveur :

```bash
mkdir -p /opt/sauvegardes /var/opt/mssql/backup
chown mssql:mssql /var/opt/mssql/backup
install -m 700 /tmp/sauvegarde-sql.sh /opt/sauvegardes/sauvegarde-sql.sh
install -m 600 /tmp/sauvegarde-sql.conf.exemple /etc/sauvegarde-sql.conf
cp /tmp/creer-compte-sauvegarde.sql /opt/sauvegardes/
```

## 2. Choisir le mot de passe du compte de sauvegarde

```bash
sed -i "s/^SQL_MOT_DE_PASSE=.*/SQL_MOT_DE_PASSE=\"Sv-$(openssl rand -base64 24 | tr -d '\/+=')\"/" /etc/sauvegarde-sql.conf
```

Le mot de passe est écrit dans `/etc/sauvegarde-sql.conf`, lisible par root seulement. Pas besoin de le retenir.

## 3. Créer le compte SQL de sauvegarde

Le mot de passe `sa` est demandé :

```bash
( . /etc/sauvegarde-sql.conf; /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -v MDP="$SQL_MOT_DE_PASSE" -i /opt/sauvegardes/creer-compte-sauvegarde.sql )
```

Doit afficher : `Compte sauvegarde prêt.`

Ce compte peut seulement sauvegarder les bases et vérifier les fichiers. Il ne lit pas les données.

## 4. Premier essai à la main

```bash
/opt/sauvegardes/sauvegarde-sql.sh complete
ls -lh /var/opt/mssql/backup/
```

Doit afficher `db_finama : OK`, puis `Terminé.`

Puis l'essai de la différentielle :

```bash
/opt/sauvegardes/sauvegarde-sql.sh diff
```

## 5. Lancer les sauvegardes automatiquement

```bash
install -m 644 /tmp/sauvegarde-sql.cron /etc/cron.d/sauvegarde-sql
```

Le lendemain, vérifier le journal :

```bash
tail -20 /var/log/sauvegarde-sql.log
```

## 6. Copie hors du serveur (chiffrée)

Une copie restée sur le serveur disparaît avec lui (panne, piratage, fermeture du compte chez l'hébergeur).

1. Créer un compte de stockage, par exemple **Backblaze B2** (10 Go gratuits), et un « bucket » privé `finama-sauvegardes`, puis une clé d'application limitée à ce bucket.
2. Installer rclone : `apt install -y rclone`
3. `rclone config` :
   - un stockage `b2` nommé `b2`, avec la clé de l'étape 1 ;
   - puis un stockage de type `crypt` nommé `sauvegardes-chiffrees`, qui pointe sur `b2:finama-sauvegardes`, avec un mot de passe généré.
   - **Noter les mots de passe du chiffrement dans un gestionnaire de mots de passe** : sans eux, les copies sont illisibles, même pour toi.
4. Dans `/etc/sauvegarde-sql.conf` : `RCLONE_DISTANT="sauvegardes-chiffrees:"`
5. Essai : `/opt/sauvegardes/sauvegarde-sql.sh complete`, puis `rclone ls sauvegardes-chiffrees:`

## 7. Être prévenu si une sauvegarde échoue

1. Sur https://healthchecks.io (gratuit), créer un contrôle « Sauvegarde SQL » : période 1 jour, tolérance 6 heures, alerte par e-mail.
2. Copier son adresse de ping dans `HEALTHCHECK_URL` de `/etc/sauvegarde-sql.conf`.

Un e-mail arrive si une sauvegarde échoue, ou si aucune n'arrive (serveur éteint, cron arrêté).

## 8. Restaurer (en cas de problème, et pour le test mensuel)

Test mensuel, sur une base à part (la vraie base n'est pas touchée) :

```bash
cd /var/opt/mssql/backup
gunzip -k db_finama_AAAA-MM-JJ_0200_complete.bak.gz
/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -Q "RESTORE FILELISTONLY FROM DISK = N'/var/opt/mssql/backup/db_finama_AAAA-MM-JJ_0200_complete.bak'"
```

La dernière commande donne les noms logiques des fichiers (colonne `LogicalName`). On les met dans `MOVE` :

```bash
/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -Q "RESTORE DATABASE [db_finama_test] FROM DISK = N'/var/opt/mssql/backup/db_finama_AAAA-MM-JJ_0200_complete.bak' WITH MOVE N'NOM_LOGIQUE_DONNEES' TO N'/var/opt/mssql/data/db_finama_test.mdf', MOVE N'NOM_LOGIQUE_JOURNAL' TO N'/var/opt/mssql/data/db_finama_test_log.ldf', RECOVERY"
```

Vérifier que les données sont là, puis supprimer la base de test et le `.bak` décompressé :

```bash
/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -Q "DROP DATABASE [db_finama_test]"
rm /var/opt/mssql/backup/*.bak
```

Pour revenir à une heure de la journée : restaurer la complète de la nuit `WITH NORECOVERY`, puis la différentielle voulue `WITH RECOVERY`.
