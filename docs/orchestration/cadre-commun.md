# Cadre commun des briefs (tous agents)

Texte joint par l'orchestrateur à chaque brief de sous-agent. Il complète `CLAUDE.md`. À recopier dans le dossier temporaire d'une nouvelle session et à citer en tête de chaque brief.

**Cadre commun des agents Unbot** (repo GitHub `davidgodefroid/unbot`, shooter AR iOS/Android)

- Tu démarres sans contexte : lis `CLAUDE.md` en entier, puis les sections de `docs/spec.md` citées dans ton brief, `docs/versions.md` (versions figées ET section « Décisions de l'orchestrateur »), `docs/adr/0001-contrats-initiaux.md`.
- Contrats non modifiables : `core/Runtime/Contracts/`, `proto/`, `balance/` et `balance/schema/`, `docs/rpc.md`, les fichiers déjà présents dans `server/migrations/`. Bloqué par un contrat : signale-le, ne le contourne pas. N'écris jamais hors du périmètre de ton brief. Ne modifie ni `CLAUDE.md`, ni `docs/spec.md`, ni `docs/status.md`.
- Ne suppose aucune API d'AR Foundation, de Nakama ou de H3 : lis les sources ou la documentation à la version figée (via `raw.githubusercontent.com`, `proxy.golang.org`, `pkg.go.dev` s'il est joignable, module téléchargé dans le cache Go, etc.). Plusieurs hôtes sont bloqués par le proxy de cette session (`docs.unity3d.com`, `packages.unity.com`, `heroiclabs.com`, l'API GitHub des dépôts tiers) : ne contourne pas, lis ailleurs, et dis ce que tu n'as pas pu confirmer.
- Ne déclare jamais vérifié ce que tu n'as pas observé. Unity n'est pas disponible ici et la CI Unity n'a pas encore de licence : tout code Unity est « écrit, non compilé », dis-le. Ne désactive ni n'affaiblis jamais un test.
- Aucun secret, clé, certificat ni `.env` dans Git ; aucun asset payant ; aucun SDK publicitaire ou d'analyse ; aucun service tiers ajouté ; aucune image caméra enregistrée ou transmise. N'envoie aucune information sur le projet ou son auteur à un service externe.
- Outils présents : dotnet 10.0.115, Go (1.27.3 téléchargé automatiquement par la ligne `go 1.27.3` d'un `go.mod` ; n'ajoute PAS de ligne `toolchain` identique, Go la refuse), buf 1.75.0, golangci-lint (lance `tools/cloud-setup.sh` s'il est plus ancien que 2.15.0), gitleaks, shellcheck, Docker (si `docker ps` échoue, lance `dockerd >/tmp/dockerd.log 2>&1 &` et attends quelques secondes ; Docker Hub est joignable).
- Avant de rendre la main : `tools/check.sh <zone>` doit passer pour chaque zone que tu touches (`core`, `server`, `proto`, `balance`, `client`, `repo`), et `tools/check.sh repo`. Donne la sortie observée.
- Git : `git fetch origin main && git checkout -b <branche> origin/main`. Une PR touche un seul dossier de premier niveau et fait moins de 400 lignes modifiées hors code généré : découpe en PR empilées (`<branche>`, `<branche>-2`, … chaque PR a pour `base` la branche précédente) plutôt que de bâcler les tests ; si un morceau cohérent dépasse, signale-le. Commits Conventional Commits terminés par ces deux lignes :
  `Co-Authored-By: Claude Fable 5.2 <noreply@anthropic.com>`
  `Claude-Session: https://claude.ai/code/session_01YF8fKudh13ThMc987qb59w`
  Pousse dès qu'un commit est utile (`git push -u origin <branche>`, jusqu'à 4 essais sur erreur réseau). Ouvre les PR par REST (`gh pr` et `gh issue` sont bloqués) : `gh api -X POST repos/davidgodefroid/unbot/pulls -f title=... -f head=<branche> -f base=<base> -f body=...` ; le corps référence l'issue (`Refs #N`), résume, liste les commandes lancées avec leur résultat, a une section « Non vérifié », et se termine par
  `🤖 Generated with [Claude Code](https://claude.com/claude-code)` puis une ligne vide puis `https://claude.ai/code/session_01YF8fKudh13ThMc987qb59w`.
  Ne fusionne jamais. Aucun nom de modèle dans les commits, PR ou fichiers.
- À rendre : liens des PR dans l'ordre de fusion, résumé en cinq lignes, sortie observée des vérifications, ce que tu n'as pas pu vérifier, questions ouvertes.

- **Le conteneur peut redémarrer à tout moment et arrêter ton travail** (c'est déjà arrivé) : commite et POUSSE après chaque étape utile, au moins toutes les 20 à 30 minutes (un commit `wip:` sur ta branche suffit ; la pile est fusionnée en un seul squash). Ne garde rien d'important hors de Git. Ne lance pas d'attente en arrière-plan pour la CI à la fin : lis son état une fois par `gh api .../check-runs`, et rends ton compte rendu même si elle tourne encore, en le disant.
