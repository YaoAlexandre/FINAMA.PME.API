# Déploie l'API et le web Finama ensemble sur le serveur de production.
#
#   powershell -ExecutionPolicy Bypass -File D:\source\repos\Finama\deploy\deploiement\deployer.ps1
#
# Étapes : vérifications → publication Release des deux projets → envoi → sur le serveur : sauvegarde de la base,
# copie de secours, remplacement de l'API (migrations appliquées au démarrage), contrôle /health, remplacement du web.
# Le mot de passe du serveur est demandé deux fois (envoi, puis installation).
param(
    [string]$Serveur = "root@162.246.19.12"
)
$ErrorActionPreference = "Stop"

$api     = "D:\source\repos\Finama\Finama.API"
$web     = "D:\source\repos\Finama.Web\Finama.Web"
# Dossiers de sortie imposés (-o) : ne dépendent plus du profil ni du runtime (linux-x64)
$apiOut  = Join-Path $env:TEMP "finama-publication\api"
$webOut  = Join-Path $env:TEMP "finama-publication\web"
$travail = Join-Path $env:TEMP "finama-deploiement"

function Etape([string]$texte) { Write-Host ""; Write-Host "=== $texte" -ForegroundColor Cyan }
function Stop-Deploiement([string]$texte) { Write-Host ""; Write-Host "!!! $texte" -ForegroundColor Red; exit 1 }

# ── 1. Vérifications ──────────────────────────────────────────────────────────────────────────────
Etape "1/5 Vérifications"
$config = Get-Content "$web\wwwroot\appsettings.json" -Raw
if ($config -notmatch '(?m)^\s*"BaseUrl"\s*:\s*"https://api\.finamaweb\.com/"') {
    Stop-Deploiement "wwwroot\appsettings.json du web ne pointe pas sur https://api.finamaweb.com/ : corrigez BaseUrl avant de publier."
}
if (Test-Path "$web\wwwroot\appsettings.Development.json") {
    Stop-Deploiement "wwwroot\appsettings.Development.json existe dans le web : supprimez-le avant de publier."
}
foreach ($depot in @("D:\source\repos\Finama", "D:\source\repos\Finama.Web")) {
    $branche = git -C $depot branch --show-current
    $modifs  = git -C $depot status --porcelain | Where-Object { $_ -notmatch 'pubxml\.user|wwwroot/appsettings\.json|\.\./marketing|^\?\? marketing/' }
    Write-Host "$depot : branche $branche"
    if ($modifs) { Write-Host "  Modifications non commitées :" -ForegroundColor Yellow; $modifs | ForEach-Object { Write-Host "    $_" } }
}
$reponse = Read-Host "Déployer ces versions en production ? (o/n)"
if ($reponse -ne "o") { Stop-Deploiement "Déploiement annulé." }

# ── 2. Publication ────────────────────────────────────────────────────────────────────────────────
Etape "2/5 Publication de l'API (Release, Linux)"
if (Test-Path $apiOut) { Remove-Item $apiOut -Recurse -Force }
dotnet publish $api -c Release -p:PublishProfile=FolderProfile -o $apiOut
if ($LASTEXITCODE -ne 0) { Stop-Deploiement "La publication de l'API a échoué (l'API Release tourne-t-elle encore sur ce PC ?)." }
if (-not (Test-Path "$apiOut\Finama.API.dll")) { Stop-Deploiement "Finama.API.dll introuvable dans $apiOut" }

Etape "3/5 Publication du web (Release)"
if (Test-Path $webOut) { Remove-Item $webOut -Recurse -Force }
dotnet publish $web -c Release -p:PublishProfile=FolderProfile -o $webOut
if ($LASTEXITCODE -ne 0) { Stop-Deploiement "La publication du web a échoué." }
if (-not (Test-Path "$webOut\wwwroot\index.html")) { Stop-Deploiement "index.html introuvable dans $webOut\wwwroot" }

# ── 3. Envoi ──────────────────────────────────────────────────────────────────────────────────────
Etape "4/5 Envoi sur le serveur (mot de passe du serveur)"
if (Test-Path $travail) { Remove-Item $travail -Recurse -Force }
New-Item -ItemType Directory -Force $travail | Out-Null
tar -czf "$travail\api.tgz" -C $apiOut .
if ($LASTEXITCODE -ne 0) { Stop-Deploiement "Archive de l'API impossible." }
tar -czf "$travail\web.tgz" -C "$webOut\wwwroot" .
if ($LASTEXITCODE -ne 0) { Stop-Deploiement "Archive du web impossible." }
Copy-Item "$PSScriptRoot\deployer-serveur.sh" $travail
Write-Host ("API : {0:N1} Mo, web : {1:N1} Mo" -f ((Get-Item "$travail\api.tgz").Length / 1MB), ((Get-Item "$travail\web.tgz").Length / 1MB))

scp "$travail\api.tgz" "$travail\web.tgz" "$travail\deployer-serveur.sh" "${Serveur}:/tmp/"
if ($LASTEXITCODE -ne 0) { Stop-Deploiement "Envoi impossible." }

# ── 4. Installation ───────────────────────────────────────────────────────────────────────────────
Etape "5/5 Installation sur le serveur (mot de passe du serveur)"
ssh $Serveur "bash /tmp/deployer-serveur.sh"
if ($LASTEXITCODE -ne 0) { Stop-Deploiement "L'installation sur le serveur a échoué : lisez les messages ci-dessus." }

Remove-Item $travail -Recurse -Force
Write-Host ""
Write-Host "Déploiement terminé. Ouvrez https://app.finamaweb.com et faites Ctrl+F5." -ForegroundColor Green
