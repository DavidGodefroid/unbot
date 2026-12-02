# Orchestration : ce qu'une nouvelle session doit savoir

`docs/status.md` dit où en est le projet. Ce dossier dit comment la session précédente a travaillé, pour que la suivante reprenne sans réapprendre.

## Méthode

1. Un lot = un sous-agent dans son worktree, avec un brief autonome qui commence par renvoyer au cadre commun (`cadre-commun.md`, ou `cadre-commun-core.md` pour `core/`).
2. Chaque livraison passe par un sous-agent `reviewer` au contexte neuf, à qui l'on demande de chercher les défauts par l'exécution : banc de mesure indépendant, sabotage de `balance/`, mutations, scénarios d'attaque. Presque toutes les relectures ont trouvé un défaut réel.
3. L'orchestrateur relance lui-même `tools/check.sh` sur `main` fusionné avec la branche, plus un sabotage, avant de fusionner.
4. Les piles de PR empilées sont fusionnées en un seul squash depuis leur sommet : on change la base de la PR du sommet vers `main`, puis les PR inférieures sont fermées avec un renvoi.
5. Toute règle fixée là où la spec est muette, et tout écart à la spec, passe par une ADR.

## Choix du modèle des sous-agents

Le 2026-12-02, la session a atteint la limite d'usage du modèle Fable : quatre agents se sont arrêtés en même temps. Depuis, l'orchestrateur tourne sur Opus et passe toujours le modèle explicitement à chaque sous-agent (paramètre `model` de l'outil Agent), au lieu d'hériter du sien.

| Travail | Modèle |
|---|---|
| Lots d'implémentation (`core/`, `server/`, `client/`) et reprises de lots | Opus |
| Relectures `reviewer` : bancs indépendants, scénarios d'attaque, vérification contre la spec | Opus |
| Tâches mécaniques bornées (recopier des versions, renommer, mettre en forme un document) | Sonnet |

Un agent arrêté par une limite garde son worktree : commiter et pousser ce qui s'y trouve, puis relancer un agent sur le même dossier avec un autre modèle et la consigne d'origine (récupérable dans la transcription de l'agent).

## Pièges rencontrés

- **Le conteneur redémarre.** Les sous-agents en cours sont arrêtés ; leurs worktrees sous `.claude/worktrees/` survivent en général. Après un redémarrage : commiter et pousser ce qui s'y trouve, puis relancer un agent sur le même dossier avec la consigne d'origine. Demander à chaque agent de pousser après chaque étape.
- **Docker.** Relancer le démon à la main. Un conteneur de build ne passe pas le proxy TLS de la session : construire le module Go avec le cache de modules de la machine, comme le fait `server/internal/itest/`.
- **GitHub.** Les sous-commandes `pr` et `issue` de `gh` sont bloquées : tout passe par l'API REST (`gh api`). La suppression de branches distantes est refusée.
- **Hôtes bloqués.** La documentation Unity, le registre de paquets Unity, le site de Heroic Labs et l'API GitHub des dépôts tiers ne sont pas joignables. Les sources se lisent par `raw.githubusercontent.com` aux tags figés.
- **Unity n'a jamais tourné.** Tout le code de `client/` hors cœurs purs est écrit sans compilation. Les cœurs purs (`Game.AR`, `Game.Net`) sont testés hors Unity par `tools/check.sh ar` et `tools/check.sh net`.
- **Contexte des agents.** Un agent qui a beaucoup travaillé approche de sa limite : pour un nouveau tour de corrections, lancer un agent neuf sur la même branche plutôt que de reprendre l'ancien.
- **Texte écrit par le shell.** Un texte contenant des accents graves passé dans un bloc non protégé est exécuté par le shell. Écrire les fichiers Markdown avec l'outil d'écriture de fichiers, pas par une commande.
- **Contrat de match.** Une ADR qui ajoute un champ au proto doit, dans la même PR, compléter `core/Runtime/Contracts/Match.cs` (le test `ContractAlignmentTests` compare les énumérations) et régénérer `server/gen/matchpb/` avec `server/genproto.sh` (contrôlé en CI depuis #404 et #416). Deux fois, `main` a été cassé pour l'avoir oublié (#348, #435). Les agents du client gardaient aussi des types provisoires du même nom que ceux ajoutés ensuite au contrat : leur demander d'utiliser les types du contrat dès qu'ils existent.
- **Fusion d'une PR basée sur une pile déjà fusionnée en squash.** Elle devient non fusionnable : recréer une branche depuis `main` avec les seuls fichiers de la PR (`git checkout <branche> -- <fichiers>`), comme pour #368 et #414.
