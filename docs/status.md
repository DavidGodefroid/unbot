# État du projet

Tenu par l'orchestrateur. Dernière mise à jour : 2026-12-01.

## Jalons

| Jalon | État | Critère automatique | Test humain |
|---|---|---|---|
| M0 Fondations | En cours | — | En attente |
| M1 Cœur de combat | Non démarré | — | Aucun |
| M2 AR solo, prototype | Non démarré | — | En attente |
| M3 Solo complet | Non démarré | — | En attente |
| M4 Monde permanent | Non démarré | — | En attente |
| M5 Escouade | Non démarré | — | En attente |
| M6 Bêta | Non démarré | — | En attente |

## Lots

Les numéros renvoient aux issues GitHub. Les 26 lots de l'annexe G sont les issues #1 à #26, étiquetées par jalon (`M0` à `M6`) et par zone (`area:*`).

| Jalon | Lot | Issue | État |
|---|---|---|---|
| M0 | Amorçage : `docs/spec.md`, `CLAUDE.md`, `docs/status.md` | — | Fait |
| M0 | Relais cloud : `tools/cloud-setup.sh`, `tools/orchestrator-prompt.txt` | — | Fait |
| M0 | Labels et issues de l'annexe G | — | Fait |
| M0 | Contrats | #2 | Fait (PR #28), relus par un `reviewer` |
| M0 | Structure : fichiers communautaires | #1 | Fait (PR #27) |
| M0 | Structure : `tools/check.sh`, `tools/tests/`, `cloud-setup.sh` figé | #1 | Fait (PR #30, #31). Relu : deux contournements par variable d'environnement trouvés et corrigés |
| M0 | `docs/versions.md` | #3 | Fait (PR #29). Recoupé par l'orchestrateur sur les registres, pas par un `reviewer` séparé |
| M0 | Workflows CI, Docker Compose, fastlane | #3 | Fait (PR #59 à #62). `core`, `proto`, `repo`, `tools`, `server` verts sur `main` ; jobs Unity ignorés faute de licence ; `release.yml` jamais exécuté. Suite faite (PR #96 à #98) : `release.yml` refuse un tag hors de `main`, zone `check.sh ar`, `.meta` de `core/` vérifiés |
| M0 | Projet Unity vide | #4 | Fusionné (PR #36), **écrit sans éditeur, jamais ouvert ni compilé**. Voir `client/README.md`, « Première ouverture » |
| M1 | Chargement de `balance/` | #8 | Fait (PR #33, #35) |
| M1 | `FakeWorldGeometry`, hasard, horloge, A* | #9, #7 | Fait (PR #34, #37 à #40) |
| M1 | Armes et tir | #5 | Fait (PR #47 à #57). Relu : cadences contraintes par des comptes exacts, boucles de test bornées |
| M1 | Vie, série, score, progression | #6 | Fait (PR #42 à #46) |
| M1 | Directeur d'apparition, objets | #8 | Fait (PR #48 à #58) |
| M1 | Machine à états des robots, jetons | #7 | Fait (PR #85 à #94). Relu : quatre défauts trouvés par simulation et corrigés ; invariants vérifiés sur 144 simulations de 120 s. La version corrigée n'a pas eu de seconde relecture indépendante : la boucle de simulation (#9) sert de contre-épreuve |
| M1 | Boucle de simulation, joueur simulé, reproductibilité | #9 | Agent en cours (`core/9-simulation`) |
| M2 | Grille d'occupation | #10 | Fait (PR #64 à #71). Cœur pur : 76 tests hors Unity. Adaptateurs AR Foundation **non compilés**. Budget de 4 ms non tenu au pire cas sur poste de travail (médiane 4 ms) : risque ouvert, Burst prévu à M3 |
| M2 | Sol, navigation, `IWorldGeometry`, pose, occlusion | #11 | Agent en cours (`client/11-monde`) |
| M4 | Module Go, profil, cellules, menace | #17 | Fait (PR #72 à #81, #95). Tests d'intégration contre Nakama 3.42.0 relancés par l'orchestrateur. Relu : un client pouvait forger son profil avant sa création, corrigé |
| M4 | Rencontres, vraisemblance, classements | #18 | Agent en cours (`server/18-rencontres`) |

La CI tourne sur `main` et sur les PR depuis la fusion de #61. Les piles de PR sont fusionnées en un seul squash depuis leur sommet ; les PR inférieures sont fermées avec un renvoi. Avant chaque fusion, l'orchestrateur relance `tools/check.sh` sur `main` fusionné avec la branche, plus un sabotage.

### Dérogations accordées

- Taille supérieure à 400 lignes : contrats (#28), fichiers communautaires (#27), chargement de `balance/` (#35), `check.sh` (#30), A* (#40), projet Unity (#36). Lots de fondation difficiles à couper sans casser leurs tests.
- #36 touche `client/` et ajoute des `.meta` dans `core/` (GUID stables du paquet local).

### Vérifications faites sur les contrats (2026-12-01, session cloud)

- `core/` : `dotnet format --verify-no-changes`, build sans avertissement, 11 tests xUnit verts, couverture de lignes 100 % (propriétés automatiques exclues).
- `proto/` : `buf lint` passe. `buf breaking` sans objet : pas encore de proto sur `main`.
- `balance/` : les sept fichiers valident leur schéma (draft 2020-12) ; quatre fichiers falsifiés sont rejetés.
- `server/migrations/0001_init.sql` : appliquée deux fois de suite sur PostgreSQL 16 en conteneur, sans erreur.
- Non vérifié : compilation de `core/` par Unity (asmdef, `csc.rsp`), faute d'éditeur et de CI Unity.

## Points de conception à juger sur appareil

- Grille d'occupation : un mur vu sous une incidence de 65° à 75° n'est plein qu'à 40 % (les rayons qui vont plus loin sur le mur vident ses voxels). Limite de l'algorithme de l'annexe E, connue et testée.
- Hypothèses des adaptateurs AR à confirmer : formats de profondeur et de confiance par plateforme, orientation en portrait, intrinsèques sur ARCore, horodatage des images de profondeur. Liste dans `client/README.md`.
- Petits intérieurs peu peuplés : le salon de test (21,5 m²) ne reçoit que 2 robots sur un groupe prévu de 4 à 6, faute de points d'apparition valides (3 m du joueur, 0,5 m des obstacles, hors de vue ou à plus de 4 m).
- Objets en extérieur : la spec les place à 15–50 m, la grille d'occupation couvre 15 m. À traiter par le lot #11.

## En attente d'une action humaine

| Besoin | Bloque | Valeur appliquée en attendant |
|---|---|---|
| Accès de la session cloud aux hôtes de documentation Unity (`docs.unity3d.com`, `packages.unity.com`, `unity.com`) et changeset de l'éditeur 6000.3.29f1 | Lecture de la doc AR Foundation figée par les agents | Doc lue au tag 6.3.5 sur des miroirs GitHub, voir `docs/versions.md` |
| Activer « Private vulnerability reporting » et fournir une adresse de contact (`SECURITY.md`, `CODE_OF_CONDUCT.md`) | Rien | Aucun canal de signalement privé opérationnel |
| Première ouverture de `client/` dans Unity 6000.3.29f1 et rapport (compilation, `ProjectSetup.Apply`, `packages-lock.json`) : 15 étapes dans `client/README.md` | Tout le code client, écrit sans compilation | Relecture contre les sources des paquets |
| Textes d'usage caméra et localisation (stores), aujourd'hui en brouillon anglais | Publication | Brouillon |
| Protection de la branche `main` et approbation obligatoire sur l'environnement GitHub `release` | Sécurité de la chaîne de release | `release.yml` refusera un tag hors de `main` (en cours) |
| Licence Unity pour la CI (secrets GitHub) | Tests et builds Unity en CI | Code client écrit et relu sans compilation |
| Comptes Apple Developer et Google Play Console, certificats | Builds installables, tests sur téléphone | Les lots continuent |
| Téléphones de test, un par niveau A, B, C | Fermeture de M0, M2, M3, M4, M5, M6 | Check-lists préparées dans `docs/device-tests/` |
| Recherche d'antériorité de marque pour « Unbot » | Publication | Nom Unbot, identifiant `dev.unbot.app` |
| Confirmation de la licence | Publication | Apache-2.0 (code), CC BY 4.0 (assets) |
| Hébergeur de staging et de production | Test de charge M6 | Docker Compose en local |
| Direction artistique des robots | Rien | Annexe C |
| Relecture juridique de la politique de confidentialité | Publication sur les stores | Brouillon |

## Environnement de l'orchestrateur

L'orchestration tourne en session cloud Claude Code, relancée avec `claude --cloud "$(cat tools/orchestrator-prompt.txt)"`. `tools/cloud-setup.sh` installe `dotnet`, `buf`, `golangci-lint`, `gitleaks` et `git-lfs` ; vérifié le 2026-12-01 dans un conteneur Ubuntu 24.04 neuf (.NET 10.0.404, buf 1.75.0, golangci-lint 2.15.0, gitleaks 8.30.1, git-lfs 3.4.1). Unity ne se vérifie que par la CI.

Constaté le 2026-12-01 en session cloud : `https://dot.net/v1/dotnet-install.sh` redirige vers un hôte refusé par le proxy, donc `cloud-setup.sh` laisse `dotnet` manquant. Contournement : `apt-get install -y dotnet-sdk-10.0` (10.0.115). Correction du script confiée au lot `tools/check.sh`. Docker fonctionne après un `dockerd` lancé à la main.

## Décisions prises

- ADR 0003, interprétations retenues pour l'IA des robots (annexe B) et la grille d'occupation (annexe E) : `docs/adr/0003-ia-des-robots-et-grille.md`.
- ADR 0002, valeurs absentes de la spec ajoutées à `balance/` (vie à la relève 50, nouvelle tentative de placement 1 s, portée de tir 200 m) et règles fixées pendant M1 : `docs/adr/0002-valeurs-absentes-de-la-spec.md`.
- ADR 0001, contrats initiaux : `docs/adr/0001-contrats-initiaux.md`. Trois valeurs d'équilibrage que la spec ne chiffre pas y sont posées par défaut.
