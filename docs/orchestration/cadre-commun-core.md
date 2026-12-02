# Cadre commun des briefs des lots de core/

Texte joint par l'orchestrateur à chaque brief de sous-agent. Il complète `CLAUDE.md`. À recopier dans le dossier temporaire d'une nouvelle session et à citer en tête de chaque brief.

**Cadre commun des lots M1 de `core/`** (plusieurs agents écrivent en parallèle dans `core/`, chacun dans son dossier)

- Tu démarres sans contexte : lis `CLAUDE.md`, les sections de `docs/spec.md` citées, `docs/adr/0001-contrats-initiaux.md`, tout `core/Runtime/Contracts/` et les signatures publiques de `core/Runtime/Balance/` (`BalanceConfig`, `BalanceLoader`, `*Config`).
- Contrats non modifiables : `core/Runtime/Contracts/`, `balance/`, `balance/schema/`, `proto/`, `docs/rpc.md`. Bloqué par un contrat ou par une valeur absente de `balance/` : signale-le dans ton compte rendu, n'invente pas et ne contourne pas.
- `Game.Core` : netstandard2.1, C# 9 (`LangVersion` 9.0 : pas de `record`, `init`, espace de noms de fichier, `global using`), nullable activé, avertissements = erreurs, AUCUNE dépendance (ni UnityEngine ni NuGet), `System.Numerics` pour les vecteurs. Repère : mètres, Y vers le haut, y = 0 au sol.
- AUCUNE valeur d'équilibrage en dur dans `core/Runtime` : tout vient de `BalanceConfig`. Dans les tests, charge la vraie configuration (`BalanceLoader.LoadFromDirectory` sur `balance/` trouvé en remontant depuis `AppContext.BaseDirectory`, voir `ContractAlignmentTests.FindRepoFile` / les tests existants de Balance) et écris en clair les valeurs de la spec attendues.
- Simulation déterministe à pas fixe : chaque composant est une classe simple avec des méthodes du type `Tick(float dt)` ou des fonctions pures ; le temps n'est jamais lu sur l'horloge système, le hasard passe par `IRandom`. Pas d'allocation évitable dans ce qui tourne à chaque pas (30 Hz). Pas de `Dictionary`/`HashSet` itéré dans un ordre dont dépend un résultat.
- Architecture prévue (ne déborde pas sur les dossiers des autres) : `Runtime/Combat/` (armes et tir du joueur), `Runtime/Player/` (vie, mort, série, score, progression), `Runtime/Spawning/` (directeur d'apparition, objets), `Runtime/Robots/` (machine à états, jetons), `Runtime/Navigation/` (A*), `Runtime/Testing/` (fakes), `Runtime/Simulation/` (boucle qui assemble tout, écrite plus tard). Si tu as besoin d'un type qu'un autre lot fournira, définis une petite interface ou structure dans TON dossier et décris-la dans ton compte rendu ; l'orchestrateur fera le raccord.
- Tests xUnit dans `core/Tests~/<TonDossier>/`, écrits avant le code. Un test par règle chiffrée, qui porte la valeur de la spec.
- Avant de rendre la main, depuis la racine du repo, fais passer :
  `dotnet format core/Game.Core.sln --verify-no-changes`
  `dotnet build core/Game.Core.sln -warnaserror`
  `dotnet test core/Game.Core.sln /p:CollectCoverage=true /p:Threshold=80 /p:ThresholdType=line`
  (et `tools/check.sh core` s'il existe sur ta branche). Ne commite pas de `coverage.json`. Lance `tools/gen-meta.sh` et commite les `.meta` créés pour tes nouveaux fichiers de `core/Runtime` (`tools/check.sh core` échoue s'il en manque).
- Git : pars de `origin/main` à jour (`git fetch origin main && git checkout -b <branche> origin/main`). PR de moins de 400 lignes modifiées : découpe en PR empilées (`<branche>`, `<branche>-2`, … chacune basée sur la précédente, `base` de la PR = branche précédente) plutôt que de bâcler les tests. Commits Conventional Commits terminés par ces deux lignes :
  `Co-Authored-By: Claude Fable 5.2 <noreply@anthropic.com>`
  `Claude-Session: https://claude.ai/code/session_01YF8fKudh13ThMc987qb59w`
  Pousse dès qu'un commit est utile (`git push -u origin <branche>`, jusqu'à 4 essais sur erreur réseau). Ouvre les PR par REST (`gh pr` et `gh issue` sont bloqués) : `gh api -X POST repos/davidgodefroid/unbot/pulls -f title=... -f head=<branche> -f base=<base> -f body=...` ; le corps référence l'issue (`Refs #N`), résume, liste les commandes lancées et leur résultat, et se termine par
  `🤖 Generated with [Claude Code](https://claude.com/claude-code)` puis une ligne vide puis `https://claude.ai/code/session_01YF8fKudh13ThMc987qb59w`.
  Ne fusionne jamais. Aucun nom de modèle dans les commits, PR ou fichiers.
- À rendre : liens des PR dans l'ordre de fusion, résumé en cinq lignes, API publique (signatures), valeurs ou règles de la spec que tu n'as pas pu implémenter et pourquoi, questions ouvertes, ce que tu n'as pas pu vérifier.

- **Le conteneur peut redémarrer à tout moment et arrêter ton travail** (c'est déjà arrivé) : commite et POUSSE après chaque étape utile, au moins toutes les 20 à 30 minutes (un commit `wip:` sur ta branche suffit ; la pile est fusionnée en un seul squash). Ne garde rien d'important hors de Git. Ne lance pas d'attente en arrière-plan pour la CI à la fin : lis son état une fois par `gh api .../check-runs`, et rends ton compte rendu même si elle tourne encore, en le disant.
