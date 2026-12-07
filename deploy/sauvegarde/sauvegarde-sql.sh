#!/usr/bin/env bash
# Sauvegarde des bases SQL Server du serveur de production.
#
#   sauvegarde-sql.sh complete   → sauvegarde complète (chaque nuit)
#   sauvegarde-sql.sh diff       → sauvegarde différentielle (dans la journée)
#
# Réglages : /etc/sauvegarde-sql.conf (voir sauvegarde-sql.conf.exemple).
# Chaque fichier est vérifié (RESTORE VERIFYONLY), compressé, puis copié hors du serveur si rclone est configuré.
# Journal : /var/log/sauvegarde-sql.log (redirigé par la tâche cron).
set -euo pipefail

MODE="${1:-}"
case "$MODE" in
  complete|diff) ;;
  *) echo "Usage : $0 complete|diff" >&2; exit 2 ;;
esac

CONF=/etc/sauvegarde-sql.conf
[ -r "$CONF" ] || { echo "Fichier de réglages $CONF introuvable." >&2; exit 2; }
# shellcheck source=/dev/null
. "$CONF"

: "${BASES:?BASES manquant dans $CONF}"
: "${SQL_UTILISATEUR:?SQL_UTILISATEUR manquant dans $CONF}"
: "${SQL_MOT_DE_PASSE:?SQL_MOT_DE_PASSE manquant dans $CONF}"
DOSSIER="${DOSSIER:-/var/opt/mssql/backup}"
GARDE_LOCALE_JOURS="${GARDE_LOCALE_JOURS:-7}"
SQLCMD="${SQLCMD:-/opt/mssql-tools18/bin/sqlcmd}"
RCLONE_DISTANT="${RCLONE_DISTANT:-}"
HEALTHCHECK_URL="${HEALTHCHECK_URL:-}"

# Une seule sauvegarde à la fois
exec 9>/var/lock/sauvegarde-sql.lock
flock -n 9 || { echo "$(date '+%F %T') [$MODE] Une sauvegarde tourne déjà : abandon." >&2; exit 1; }

journal() { echo "$(date '+%F %T') [$MODE] $*"; }

signaler() {   # signaler "" (succès) | signaler "/fail"
  [ -n "$HEALTHCHECK_URL" ] || return 0
  curl -fsS -m 10 --retry 3 "${HEALTHCHECK_URL}$1" >/dev/null || true
}

echec() {
  journal "ÉCHEC (ligne $1)."
  signaler "/fail"
  exit 1
}
trap 'echec $LINENO' ERR

# Le mot de passe passe par l'environnement de sqlcmd seulement (jamais sur la ligne de commande, visible dans ps)
sql() { SQLCMDPASSWORD="$SQL_MOT_DE_PASSE" "$SQLCMD" -S localhost -U "$SQL_UTILISATEUR" -C -b -l 30 -Q "$1"; }

HORODATAGE=$(date +%F_%H%M)
JOUR_SEMAINE=$(date +%u)   # 7 = dimanche
JOUR_MOIS=$(date +%d)

journal "Début ($BASES)."
for BASE in $BASES; do
  FICHIER="$DOSSIER/${BASE}_${HORODATAGE}_${MODE}.bak"
  if [ "$MODE" = complete ]; then
    OPTIONS="CHECKSUM, INIT"
  else
    OPTIONS="DIFFERENTIAL, CHECKSUM, INIT"
  fi

  sql "BACKUP DATABASE [$BASE] TO DISK = N'$FICHIER' WITH $OPTIONS" >/dev/null
  sql "RESTORE VERIFYONLY FROM DISK = N'$FICHIER' WITH CHECKSUM" >/dev/null
  gzip -f "$FICHIER"
  journal "$BASE : OK, $(du -h "$FICHIER.gz" | cut -f1) → $FICHIER.gz"

  if [ -n "$RCLONE_DISTANT" ]; then
    rclone copy "$FICHIER.gz" "$RCLONE_DISTANT/quotidien/"
    if [ "$MODE" = complete ] && [ "$JOUR_SEMAINE" = 7 ]; then
      rclone copy "$FICHIER.gz" "$RCLONE_DISTANT/hebdo/"
    fi
    if [ "$MODE" = complete ] && [ "$JOUR_MOIS" = 01 ]; then
      rclone copy "$FICHIER.gz" "$RCLONE_DISTANT/mensuel/"
    fi
    journal "$BASE : copié hors du serveur."
  fi
done

# Ménage : copies locales, puis copies distantes
find "$DOSSIER" -maxdepth 1 -name '*.bak.gz' -mtime +"$GARDE_LOCALE_JOURS" -delete
if [ -n "$RCLONE_DISTANT" ]; then
  rclone delete --min-age "${GARDE_DISTANTE_QUOTIDIEN:-14d}" "$RCLONE_DISTANT/quotidien/"
  rclone delete --min-age "${GARDE_DISTANTE_HEBDO:-35d}"     "$RCLONE_DISTANT/hebdo/"
  rclone delete --min-age "${GARDE_DISTANTE_MENSUEL:-366d}"  "$RCLONE_DISTANT/mensuel/"
fi

journal "Terminé."
signaler ""
