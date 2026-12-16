#!/usr/bin/env bash
# Partie serveur du déploiement (lancée par deployer.ps1, en root).
# Attend /tmp/api.tgz et /tmp/web.tgz. Remplace l'API (/var/www/finama-api) puis le web (/var/www/finama-app/wwwroot).
# Les fichiers appsettings*.json, .env (et tout fichier caché) du serveur ne sont JAMAIS remplacés ni supprimés.
set -euo pipefail

API_DIR=/var/www/finama-api
WEB_DIR=/var/www/finama-app/wwwroot
SERVICE=finama-api
SECOURS=/var/backups/finama
DEPOT=/tmp/finama-deploiement
HORODATAGE=$(date +%F_%H%M)

etape() { echo; echo "=== $*"; }
echec() { echo; echo "!!! ÉCHEC : $*"; echo "!!! Pour revenir en arrière : bash /tmp/deployer-serveur.sh retour $HORODATAGE"; exit 1; }

# ── Retour arrière : bash deployer-serveur.sh retour AAAA-MM-JJ_HHMM ──────────────────────────
if [ "${1:-}" = retour ]; then
  H="${2:-}"
  [ -n "$H" ] || { echo "Indiquez la date de la copie de secours : ls $SECOURS"; exit 2; }
  etape "Retour à la version du $H"
  systemctl stop "$SERVICE"
  rm -rf "$API_DIR" && tar -xzf "$SECOURS/api_$H.tgz" -C /var/www
  rm -rf "$WEB_DIR" && tar -xzf "$SECOURS/app_$H.tgz" -C /var/www
  systemctl start "$SERVICE"
  echo "Version précédente remise. (La base garde la migration : elle n'ajoute que des colonnes.)"
  exit 0
fi

[ -f /tmp/api.tgz ] && [ -f /tmp/web.tgz ] || echec "fichiers /tmp/api.tgz et /tmp/web.tgz absents"
command -v rsync >/dev/null || apt-get install -y rsync

etape "1/6 Sauvegarde de la base"
/opt/sauvegardes/sauvegarde-sql.sh complete || echec "sauvegarde de la base"

etape "2/6 Copie de secours des versions actuelles"
mkdir -p "$SECOURS" && chmod 700 "$SECOURS"   # les copies contiennent le .env : root seulement
tar -czf "$SECOURS/api_$HORODATAGE.tgz" -C /var/www finama-api
tar -czf "$SECOURS/app_$HORODATAGE.tgz" -C /var/www finama-app/wwwroot
ls -1t "$SECOURS"/api_*.tgz | tail -n +4 | xargs -r rm --   # garde les 3 dernières
ls -1t "$SECOURS"/app_*.tgz | tail -n +4 | xargs -r rm --
echo "Copies : $SECOURS/api_$HORODATAGE.tgz et app_$HORODATAGE.tgz"

etape "3/6 Préparation des nouveaux fichiers"
rm -rf "$DEPOT" && mkdir -p "$DEPOT/api" "$DEPOT/web"
tar -xzf /tmp/api.tgz -C "$DEPOT/api"
tar -xzf /tmp/web.tgz -C "$DEPOT/web"
[ -f "$DEPOT/api/Finama.API.dll" ] || echec "Finama.API.dll absent de l'archive API"
[ -f "$DEPOT/web/index.html" ] || echec "index.html absent de l'archive web"
for f in "$DEPOT"/api/appsettings*.json; do
  b=$(basename "$f")
  if [ -f "$API_DIR/$b" ] && ! cmp -s "$f" "$API_DIR/$b"; then
    echo "Info : $b du serveur est conservé (différent de celui du PC). Si de nouveaux réglages ont été ajoutés, reportez-les à la main."
  fi
done

etape "4/6 API : arrêt, remplacement, redémarrage"
DEBUT=$(date '+%F %T')
systemctl stop "$SERVICE"
# Jamais touchés : réglages (appsettings*.json), secrets (.env et autres fichiers cachés), journaux, certificats
rsync -a --delete \
  --exclude 'appsettings*.json' --exclude '.*' --exclude 'logs/' --exclude '*.pfx' --exclude '*.pem' \
  "$DEPOT/api/" "$API_DIR/"
[ -f "$API_DIR/.env" ] && echo ".env du serveur conservé."
find "$API_DIR" -not -name '.env' -exec chown www-data:www-data {} +   # le .env reste root:www-data, lecture seule pour l'API
systemctl start "$SERVICE"

echo "Attente de l'API (migrations comprises)…"
OK=0
for _ in $(seq 1 60); do
  if curl -fsS -m 5 http://localhost:5000/health >/dev/null 2>&1; then OK=1; break; fi
  sleep 2
done
journalctl -u "$SERVICE" --since "$DEBUT" --no-pager | grep -E "FINAMA INIT|fail|Exception" | tail -5 || true
[ "$OK" = 1 ] || echec "l'API ne répond pas sur /health (voir : journalctl -u $SERVICE -n 50)"
echo "API OK."

etape "5/6 Web : remplacement"
mkdir -p "$WEB_DIR"
rsync -a --delete "$DEPOT/web/" "$WEB_DIR/"
chown -R www-data:www-data "$WEB_DIR"
echo "Web OK."

etape "6/6 Ménage"
rm -rf "$DEPOT" /tmp/api.tgz /tmp/web.tgz
curl -fsS -m 5 -o /dev/null -w "api.finamaweb.com/health : %{http_code}\n" https://api.finamaweb.com/health || true
curl -fsS -m 5 -o /dev/null -w "app.finamaweb.com : %{http_code}\n" https://app.finamaweb.com/ || true

echo
echo "Déploiement terminé ($HORODATAGE). Sur le site : Ctrl+F5 pour charger la nouvelle version."
echo "En cas de problème : bash /tmp/deployer-serveur.sh retour $HORODATAGE"
