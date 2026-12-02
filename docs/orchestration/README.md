# Orchestration : ce qu'une nouvelle session doit savoir

 dit où en est le projet. Ce dossier dit comment la session précédente a travaillé, pour que la suivante reprenne sans réapprendre.

## Méthode

1. Un lot = un sous-agent dans son worktree, avec un brief autonome qui commence par renvoyer au cadre commun (, ou  pour ).
2. Chaque livraison passe par un sous-agent  au contexte neuf, à qui l'on demande de chercher les défauts par l'exécution : banc de mesure indépendant, sabotage de , mutations, scénarios d'attaque. Presque toutes les relectures ont trouvé un défaut réel.
3. L'orchestrateur relance lui-même  sur  fusionné avec la branche, plus un sabotage, avant de fusionner.
4. Les piles de PR empilées sont fusionnées en un seul squash depuis leur sommet (on change la base de la PR du sommet vers ), les PR inférieures sont fermées avec un renvoi.
5. Toute règle fixée là où la spec est muette, et tout écart à la spec, passe par une ADR.

## Pièges rencontrés

- **Le conteneur redémarre.** Les sous-agents en cours sont arrêtés ; leurs worktrees sous  survivent en général. Après un redémarrage : commiter et pousser ce qui s'y trouve, puis relancer un agent sur le même dossier avec la consigne d'origine. Demander à chaque agent de pousser après chaque étape.
- **Docker** : relancer le démon à la main (). Un conteneur de build ne passe pas le proxy TLS de la session : construire le module Go avec le cache de modules de la machine, comme le fait .
- **Work with GitHub pull requests.

USAGE
  gh pr <command> [flags]

GENERAL COMMANDS
  create:        Create a pull request
  list:          List pull requests in a repository
  status:        Show status of relevant pull requests

TARGETED COMMANDS
  checkout:      Check out a pull request in git
  checks:        Show CI status for a single pull request
  close:         Close a pull request
  comment:       Add a comment to a pull request
  diff:          View changes in a pull request
  edit:          Edit a pull request
  lock:          Lock pull request conversation
  merge:         Merge a pull request
  ready:         Mark a pull request as ready for review
  reopen:        Reopen a pull request
  revert:        Revert a pull request
  review:        Add a review to a pull request
  unlock:        Unlock pull request conversation
  update-branch: Update a pull request branch
  view:          View a pull request

FLAGS
  -R, --repo [HOST/]OWNER/REPO   Select another repository using the [HOST/]OWNER/REPO format

INHERITED FLAGS
  --help   Show help for command

ARGUMENTS
  A pull request can be supplied as argument in any of the following formats:
  - by number, e.g. "123";
  - by URL, e.g. "https://github.com/OWNER/REPO/pull/123"; or
  - by the name of its head branch, e.g. "patch-1" or "OWNER:patch-1".

EXAMPLES
  $ gh pr checkout 353
  $ gh pr create --fill
  $ gh pr view --web

LEARN MORE
  Use `gh <command> <subcommand> --help` for more information about a command.
  Read the manual at https://cli.github.com/manual
  Learn about exit codes using `gh help exit-codes`
  Learn about accessibility experiences using `gh help accessibility` et Work with GitHub issues.

USAGE
  gh issue <command> [flags]

GENERAL COMMANDS
  create:        Create a new issue
  list:          List issues in a repository
  status:        Show status of relevant issues

TARGETED COMMANDS
  close:         Close issue
  comment:       Add a comment to an issue
  delete:        Delete issue
  develop:       Manage linked branches for an issue
  edit:          Edit issues
  lock:          Lock issue conversation
  pin:           Pin a issue
  reopen:        Reopen issue
  transfer:      Transfer issue to another repository
  unlock:        Unlock issue conversation
  unpin:         Unpin a issue
  view:          View an issue

FLAGS
  -R, --repo [HOST/]OWNER/REPO   Select another repository using the [HOST/]OWNER/REPO format

INHERITED FLAGS
  --help   Show help for command

ARGUMENTS
  An issue can be supplied as argument in any of the following formats:
  - by number, e.g. "123"; or
  - by URL, e.g. "https://github.com/OWNER/REPO/issues/123".

EXAMPLES
  $ gh issue list
  $ gh issue create --label bug
  $ gh issue view 123 --web

LEARN MORE
  Use `gh <command> <subcommand> --help` for more information about a command.
  Read the manual at https://cli.github.com/manual
  Learn about exit codes using `gh help exit-codes`
  Learn about accessibility experiences using `gh help accessibility` sont bloqués** : tout passe par  (REST). La suppression de branches distantes est refusée.
- **Hôtes bloqués** : , , , l'API GitHub des dépôts tiers. Les sources se lisent par  aux tags figés.
- **Unity n'a jamais tourné.** Tout le code de  hors cœurs purs est écrit sans compilation. Les cœurs purs (, ) sont testés hors Unity par 
==> ar : aucun fichier Unity dans les dossiers purs (Occupancy Tiers)

==> ar : build sans avertissement et tests NUnit hors Unity (9 fichier(s) de test : Occupancy Tiers)
  Determining projects to restore...
  Restored /home/user/unbot/tools/ar-pure-tests/Lib/Game.AR.Pure.csproj (in 313 ms).
  Restored /home/user/unbot/tools/ar-pure-tests/Tests/Game.AR.Pure.Tests.csproj (in 320 ms).
  1 of 3 projects are up-to-date for restore.
  Game.Core -> /home/user/unbot/core/.build/bin/Game.Core/Debug/netstandard2.1/Game.Core.dll
  Game.AR.Pure -> /tmp/tmp.HYQiepxLBp/ar/bin/Game.AR.Pure/Debug/netstandard2.1/Game.AR.Pure.dll
  Game.AR.Pure.Tests -> /tmp/tmp.HYQiepxLBp/ar/bin/Game.AR.Pure.Tests/Debug/net10.0/Game.AR.Pure.Tests.dll
Test run for /tmp/tmp.HYQiepxLBp/ar/bin/Game.AR.Pure.Tests/Debug/net10.0/Game.AR.Pure.Tests.dll (.NETCoreApp,Version=v10.0)
A total of 1 test files matched the specified pattern.

Passed!  - Failed:     0, Passed:    76, Skipped:     0, Total:    76, Duration: 12 s - Game.AR.Pure.Tests.dll (net10.0)
VSTEST_ARTIFACTS_DIRECTORY environment variable was not found, falling back to a user-private temporary directory. This is most likely caused by an outdated Microsoft.NET.Test.Sdk package reference in the test project.
    NON VÉRIFIÉ ICI : compilation par Unity et adaptateurs AR Foundation (CI client.yml).

OK : ar et .
- **Contexte des agents.** Un agent qui a beaucoup travaillé approche de sa limite : pour un nouveau tour de corrections, lancer un agent neuf sur la même branche plutôt que de reprendre l'ancien.
