#!/usr/bin/env bash
# Garde-fous communs aux publications (compagnon et addon, serveur), à sourcer.
# Le 29/11/2026, deux publications faites en parallèle depuis des commits
# différents ont fait régresser la prod : on ne publie plus que origin/main,
# et jamais une version plus ancienne que celle en ligne.
# GP_ALLOW_ANY_COMMIT=1 lève le premier garde-fou (urgence seulement).

# Le code publié est exactement origin/main, sans modification locale.
exiger_origin_main() {
	if [ "${GP_ALLOW_ANY_COMMIT:-}" = 1 ]; then
		echo "⚠ GP_ALLOW_ANY_COMMIT=1 : publication d'un commit qui n'est peut-être pas origin/main." >&2
		return
	fi
	git fetch -q origin main
	local head main
	head=$(git rev-parse HEAD)
	main=$(git rev-parse origin/main)
	if [ "$head" != "$main" ]; then
		echo "⚠ Publication refusée : le code ($(git rev-parse --short HEAD)) n'est pas origin/main ($(git rev-parse --short origin/main))." >&2
		echo "  Mets-toi à jour : git fetch origin && git checkout --detach origin/main" >&2
		exit 1
	fi
	if [ -n "$(git status --porcelain)" ]; then
		echo "⚠ Publication refusée : modifications locales non commitées." >&2
		git status --short >&2
		exit 1
	fi
}

# Version plus récente que celle publiée (companion-manifest.json en ligne).
exiger_version_plus_recente() {
	local version="$1" site="$2" en_ligne
	en_ligne=$(curl -fsS "$site/downloads/companion-manifest.json" 2>/dev/null \
		| grep -o '"version": *"[0-9.]*"' | head -1 | grep -o '[0-9][0-9.]*' || true)
	if [ -z "$en_ligne" ]; then
		echo "  (version en ligne inconnue : première publication ?)"
		return
	fi
	if [ "$version" = "$en_ligne" ]; then
		echo "⚠ La version $version est déjà en ligne : les compagnons ne la reprendront pas (republication à l'identique)." >&2
		return
	fi
	if [ "$(printf '%s\n%s\n' "$version" "$en_ligne" | sort -V | tail -1)" != "$version" ]; then
		echo "⚠ Publication refusée : la version en ligne ($en_ligne) est plus récente que $version." >&2
		exit 1
	fi
}
