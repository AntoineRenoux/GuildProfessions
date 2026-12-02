#!/usr/bin/env bash
# Redéploie le serveur Guildkeep sur le VPS depuis origin/main : remplace le
# dossier server/ puis reconstruit l'image, relancée en deux conteneurs (server :
# site et API ; bot : bot Discord). Le docker-compose.yml du VPS lui est propre :
# ce script n'y touche jamais, et s'arrête s'il n'a pas encore le service bot.
#
# Usage : scripts/deploy-server.sh
#   GP_VPS (défaut root@195.200.15.142), GP_VPS_DIR (défaut /docker/guildprofessions),
#   GP_SITE_URL (défaut https://guildkeep.warpvault.com).
set -euo pipefail

cd "$(dirname "$0")/.."
# shellcheck source=garde-fous-publication.sh
source scripts/garde-fous-publication.sh

VPS="${GP_VPS:-root@195.200.15.142}"
VPS_DIR="${GP_VPS_DIR:-/docker/guildprofessions}"
SITE_URL="${GP_SITE_URL:-https://guildkeep.warpvault.com}"

exiger_origin_main

# Sans service bot dans le compose du VPS, la nouvelle image ferait disparaître
# le bot de la prod (l'API ne l'héberge plus) : on s'arrête avant de toucher à quoi que ce soit.
if ! ssh "$VPS" "cd '$VPS_DIR' && docker compose config --services" | grep -qx bot; then
	echo "⚠ Déploiement refusé : le docker-compose.yml de $VPS:$VPS_DIR n'a pas de service « bot »." >&2
	echo "  Le bot tourne désormais dans son propre conteneur. Ajoute au compose du VPS :" >&2
	echo "    - « image: guildkeep-server » sous le service server ;" >&2
	echo "    - le service bot du docker-compose.yml du dépôt (même image, command: [\"bot\"], volume ./data)." >&2
	exit 1
fi

echo "— déploiement du serveur ($(git rev-parse --short HEAD)) sur $VPS:$VPS_DIR..."
git archive --format=tar HEAD:server | ssh "$VPS" "set -e
	cd '$VPS_DIR'
	test -f docker-compose.yml
	rm -rf server.new && mkdir server.new && tar -xf - -C server.new
	rm -rf server && mv server.new server
	docker compose build server
	docker compose up -d server bot"

echo "— vérification..."
for _ in $(seq 1 20); do
	if curl -fsS -o /dev/null "$SITE_URL/healthz"; then
		break
	fi
	sleep 3
done
curl -fsS -o /dev/null "$SITE_URL/healthz" || { echo "⚠ $SITE_URL/healthz ne répond pas." >&2; exit 1; }
sleep 10
if ssh "$VPS" "cd '$VPS_DIR' && docker compose logs bot --since 2m 2>&1" | grep -q "Commandes slash enregistrées"; then
	echo "Serveur déployé : site en ligne, bot connecté et commandes Discord enregistrées."
else
	echo "⚠ Site en ligne, mais l'enregistrement des commandes Discord n'apparaît pas dans le journal du bot : vérifie-le (docker compose logs bot)." >&2
fi
