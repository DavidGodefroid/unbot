# État du projet

Tenu par l'orchestrateur. Dernière mise à jour : 2026-12-03 (niveau D, appareils sans ARCore).

## Jalons

| Jalon | État | Critère automatique | Test humain |
|---|---|---|---|
| M0 Fondations | Écrit, en attente | CI verte sur `main` (`core`, `proto`, `server`, `repo`, `tools`, `ar`, `net`, `presentation`, `app`). **Builds iOS et Android non produits** : licence Unity absente | En attente (build installable impossible sans licence ni comptes) |
| M1 Cœur de combat | **Tenu** (2026-12-03) | Tenu : un joueur simulé termine une rencontre dans les trois pièces, en ligne et hors ligne ; même graine et mêmes entrées donnent le même résultat ; 1 278 tests, 98,8 % de lignes. Confirmé par trois relectures indépendantes | Aucun (la spec n'en demande pas) |
| M2 AR solo, prototype | Écrit, en attente | **Non vérifiable ici** : le critère demande des tests PlayMode en XR Simulation, qui exigent l'éditeur ou une licence Unity en CI. Logique vérifiée hors Unity : géométrie AR conforme à la référence, boucle de jeu identique à la simulation, tir bloqué derrière la bibliothèque | En attente : check-list `docs/device-tests/M2.md` en préparation |
| M3 Solo complet | Écrit, en attente | Chaque règle de la section 2 a un test (core). **Budget de performance dans le profileur : non vérifiable ici** (banc hors Unity seulement) | En attente (15 minutes de jeu par niveau d'appareil) |
| M4 Monde permanent | Serveur fait, en attente | Côté serveur tenu : tests d'intégration contre Nakama, résumés falsifiés rejetés (cinq relectures). Client `Game.Net` testé contre le vrai serveur hors Unity | En attente (« la progression survit à une réinstallation avec compte lié » : comptes Apple et Google) |
| M5 Escouade | Écrit, en attente | Tenu hors Unity : quatre `SquadSession` du produit (joueur et hôte) terminent une rencontre contre un vrai serveur, avec une et deux pertes d'hôte, reprise, objets ; robots affichés à moins de 20 cm au p95 de l'hôte, colocalisation parfaite (banc `check.sh squad`). `SquadRuntime`, QR et colocalisation réelle non couverts | En attente (2 à 4 téléphones) |
| M6 Bêta | Écrit, en attente | Gitleaks propre ; 1 000 joueurs tenus sur la machine locale, **pas sur l'hébergeur** (à choisir) ; check-list de la section 7 dans `docs/release-checklist.md` | En attente (TestFlight et piste interne : comptes, secrets, relecteur humain) |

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
| M1 | Boucle de simulation, joueur simulé, reproductibilité | #9 | Fait (PR #135 à #156) |
| M1 | Clôture : robots figés, serveur muet, score hors connexion, défauts d'assemblage | #9 | Fait (PR #163 à #200) |
| M1 | Mort hors connexion (ADR 0006, 0007), récompenses ordonnées et validées | #9 | Fait (PR #215 à #245, et #229 pour `Game.Net`). Relu : deux cas de série gonflée par un client non modifié trouvés et corrigés ; 120 parties sur 120 sans écart |
| M2 | Grille d'occupation | #10 | Fait (PR #64 à #71) |
| M2 | Sol, navigation, `IWorldGeometry`, pose, occlusion | #11 | Fait (PR #119 à #236) : deux relectures, règle `SurfaceAware` actée (ADR 0004 amendée). Suites faites (PR #257, #265 : navigation selon l'annexe E, vitesse datée par l'image caméra ; ADR 0004 corrigée par #266 sur la mesure des fantômes). Adaptateurs Unity **non compilés** |
| M2 | Boucle de jeu minimale (présentation) | #12 | Fait (PR #210 à #252) : relue, corrigée, correction d'intégration par l'orchestrateur. Vues Unity **non compilées** |
| M4 | Module Go, profil, cellules, menace | #17 | Fait (PR #72 à #81, #95) |
| M4 | Rencontres, vraisemblance, classements, suppression de compte, export | #18 | Fait (PR #102 à #247, suites #250) : cinq relectures |
| M4 | Client Nakama, hors connexion, cellule H3 | #19 | Fait (PR #173 à #187, retouches #201 à #205, zone `check.sh net` #197). Partie réelle jouée par le joueur simulé à travers le client contre Nakama en conteneur. Adaptateur Unity **non compilé** ; DLL H3 à déposer avec leurs licences |
| M3 | HUD complet, écrans de l'annexe C, traductions | #14 | Fait (PR #278 à #291, #334 à #341) : relu, deux défauts bloquants corrigés (boutons d'arme et de zoom inopérants, record non validé affiché), ADR 0009. Vues **non compilées** |
| M3 | Record de série seulement après validation du serveur | #328 | Fait (PR #332, #333, #400, #401, #414), relu |
| M3 | Quatre robots : modèles, animations, effets, sons synthétisés | #13 | Fait (PR #374 à #386, #399 à #422) : relu, trois défauts bloquants corrigés (point faible visuel décalé à couvert, robot touchable en l'air, pièces sous le sol). Vues **non compilées** ; captures à valider par l'humain (aucune forme humaine) |
| M3 | Niveau C, pauses de sécurité, avertissement, accessibilité | #15 | Fait (PR #436 à #470) : relu, masquage des robots derrière les volumes au niveau C (shader **non compilé**), pause de vitesse sans reprise en roulant, hystérésis, avertissement versionné par son contenu |
| M3 | Mesures de performance et optimisation | #16 | Fait (PR #493 à #527) : banc hors Unity `tools/perf/`, niveau C étalé, repli « une image sur deux » prêt ; job Burst reporté après mesure sur appareil (ADR 0003 amendée). Suite : #531 (11 Mo alloués par la mise à jour forcée), agent en cours. Profileur Unity et appareil : en attente |
| M5 | Match autoritaire, cycle de vie, relève, migration d'hôte | #20 | Fait (PR #258 à #264, #349 à #357) : relu, trois défauts bloquants corrigés (mort évitée en coupant le socket, groupe sans fin, rafale qui coupe les coéquipiers), ADR 0008. Intégration contre Nakama : 93,7 %. Budget réseau : ADR 0010 fait côté serveur (PR #405 à #421) : 17,0 et 18,0 kbit/s reçus par un non-hôte (profils léger et soutenu) contre un vrai Nakama |
| M5 | Transport de match, interpolation, conversion de repère | #21 | Fait (PR #294 à #434) : deux relectures, socket Protobuf écrit par nous (ADR 0010), horloge du match (ADR 0012) ; suite bout en bout 12/12 contre Nakama. `wss` et IL2CPP non observés |
| M5 | Quatre clients simulés, perte de l'hôte | #23 | Fait (PR #471 à #478, #502) : banc contre le vrai serveur (`tools/check.sh squad`), quatre scénarios, critère automatique de M5 tenu par le transport et le serveur |
| M5 | Banc d'escouade sur le code du produit | #23 | Fait (PR #564 à #568, #576, #567) : relu, cinq scénarios, 3/3 répétitions. Il a trouvé cinq défauts, corrigés et relus : placement en escouade 8/12 → 12/12 (#569), cadence après migration (#570) et après rafale coupée (#573), tirs des robots sur l'hôte appliqués avant acceptation (#571, #574, amendement de l'ADR 0008 #572), double réponse dans l'ancien banc (#575). Non reproduit : un robot resté vivant 300 s après deux pertes d'hôte (1 fois sur 7, avant les correctifs) |
| M5 | Colocalisation par QR, écran Escouade, escouade dans l'appli | #22 | Fait (PR #308 à #392 pour l'AR ; #487 à #491, #488, #519 à #533 pour le cœur, le transport et les suites ; #505 à #544 pour l'appli) : trois relectures, ADR 0011, 0012, 0014, 0015. Suites en cours : HUD d'escouade complet, sécurité publique dans `core/`, pseudonyme dans le codec. Biais de lacet de 1° du suivi d'image : à mesurer sur deux téléphones. Vues **non compilées** |
| M6 | Test de charge, tableaux de bord, sauvegardes | #24 | Fait (PR #320 à #368) : 1 000 joueurs tenus sur la machine locale, restauration observée, relu. Le critère de M6 attend un hébergeur |
| M6 | Confidentialité côté serveur (export complet, cellule effacée, API Nakama, pseudonyme, données Apple/Google) | #273, #275 à #277, #423 | Fait (PR #437 à #486) : relu, ADR 0013 (rétention d'une heure, menace salée, export sans secret de connexion, stockage fermé) |
| M6 | Chaîne de release, signatures, builds de bêta | #26 | Fait (PR #458 à #463) : relu ; rien n'est publié sans approbation humaine ; **inactive** tant que l'humain n'a ni comptes, ni secrets, ni relecteur distinct (voir `docs/release.md`) |
| M6 | Confidentialité, fiches stores, check-list section 7, architecture, contribution | #25 | Fait (PR #268 à #271, #292) : brouillons relus contre le code ; écarts ouverts en issues #272, #273, #275 à #277, #293 |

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

## Décision attendue de l'humain sur l'équilibrage

- **Limite de 30 demandes de rencontre par heure** (section 6, `balance/progression.json`, `max_requests_per_hour`). Un joueur simulé honnête en fait 52 à 68 par heure dans une rue, 96 à 105 dans un salon, 107 à 114 dans un couloir (deux mesures indépendantes), puisqu'un groupe arrive 20 à 40 s après la destruction du précédent : il reçoit `RATE_LIMITED` après 16 à 27 minutes et joue ensuite sans score. 150 couvrirait le pire cas mesuré. La valeur reste à 30 tant que l'humain ne la change pas ; la redélivrance d'une rencontre en cours (ADR 0005) ne compte pas dans la limite.

## Points de conception à juger sur appareil

- Bruit de profondeur réel : avec un bruit d'un écart-type de 1 cm, la règle d'intégration retenue épaissit les murs d'un voxel et un couloir de 1,2 m n'a plus de point d'apparition (ADR 0004). C'est le risque principal du test de M2.
- Comportement du suivi AR et de l'estimation de vitesse au-delà de 15 km/h.
- Hypothèses des adaptateurs AR à confirmer : formats de profondeur et de confiance par plateforme, orientation en portrait, intrinsèques sur ARCore, horodatage des images de profondeur. Liste dans `client/README.md`.
- Petits intérieurs peu peuplés : le salon de test (21,5 m²) ne reçoit que 2 robots sur un groupe prévu de 4 à 6, faute de points d'apparition valides (3 m du joueur, 0,5 m des obstacles, hors de vue ou à plus de 4 m).
- Objets en extérieur : la spec les place à 15–50 m, la grille d'occupation couvre 15 m. À traiter par le lot #11.
- Seuil « extérieur » de 100 m² pour les objets : une cour de 14 × 10 m (137,6 m² connus) est classée extérieure, donc une trousse doit être à 15 m au moins, ce qui ne tient pas dans la cour : aucun objet proposé. Valeur gardée, à juger en jeu.
- Robot repris par un nouvel hôte pendant sa visée : il attend sa pause de tir complète (3 s, 5 s pour le Tireur d'élite) et garde son laser pendant ce temps.

## Niveau D : appareils sans ARCore (ADR 0016, #580)

Décision humaine du 2026-12-03 : le jeu doit être jouable sur le seul téléphone de test, un Fairphone 6 sans ARCore (Play Store : « Votre appareil n'est pas compatible »). L'ADR 0016 compare trois options et recommande l'option a : orientation seule par le capteur fusionné, fond caméra, sol virtuel, joueur immobile, sans couverture réelle, sans occlusion, sans escouade, scores hors classements. Elle est implémentée à titre provisoire, sans rien changer aux niveaux A, B, C ni aux piliers de la spec.

**Le critère humain de M2 (tir bloqué derrière un canapé) reste non testable sur ce téléphone. Aucun rapport de niveau D ne ferme M2, M3 ni M5** : un appareil de niveau A, B ou C reste nécessaire.

## En attente d'une action humaine

| Besoin | Bloque | Valeur appliquée en attendant |
|---|---|---|
| **Valider ou refuser l'ADR 0016** (niveau D sans ARCore : écart avec les piliers « Le téléphone est l'arme » et « La couverture est réelle », ARCore optionnel au lieu de requis) | Spec à jour ; maintien du niveau D | Option a implémentée à titre provisoire |
| Accès de la session cloud aux hôtes de documentation Unity (`docs.unity3d.com`, `packages.unity.com`, `unity.com`) et changeset de l'éditeur 6000.3.29f1 | Lecture de la doc AR Foundation figée par les agents | Doc lue au tag 6.3.5 sur des miroirs GitHub, voir `docs/versions.md` |
| Activer « Private vulnerability reporting » et fournir une adresse de contact (`SECURITY.md`, `CODE_OF_CONDUCT.md`) | Rien | Aucun canal de signalement privé opérationnel |
| Première ouverture de `client/` dans Unity 6000.3.29f1 et rapport (compilation, `ProjectSetup.Apply`, `packages-lock.json`) : 15 étapes dans `client/README.md` | Tout le code client, écrit sans compilation | Relecture contre les sources des paquets |
| Textes d'usage caméra et localisation (stores), aujourd'hui en brouillon anglais | Publication | Brouillon |
| Protection de la branche `main` et approbation obligatoire sur l'environnement GitHub `release` | Sécurité de la chaîne de release | `release.yml` refusera un tag hors de `main` (en cours) |
| Satori, client d'analyse embarqué par le paquet Unity de Nakama : accepter ce code mort ou le retirer du paquet | Publication (règle « aucun SDK d'analyse ») | Jamais instancié ; `check.sh client` échoue si le code du jeu le référence |
| Déposer les DLL `pocketken.H3` 4.5.0.1 et `NetTopologySuite` 2.6.0 dans `client/Assets/Plugins/H3/` avec leurs lignes de licence, puis build IL2CPP | Cellule géographique côté client | Sans elles le client envoie une cellule vide : menace fixe de 2 |
| Apparence du Soldat (point faible imposé près du sommet du corps par `balance/robots.json`) et couleur du laser de visée (jaune `#FFD400`) | Rien | Choix de l'agent de présentation, à valider |
| Textes de l'avertissement de sécurité et des permissions | Publication | Brouillon fr/en |
| Licence Unity pour la CI (secrets GitHub) | Tests et builds Unity en CI | Code client écrit et relu sans compilation |
| Comptes Apple Developer et Google Play Console, certificats | Builds installables, tests sur téléphone | Les lots continuent |
| Téléphones de test, un par niveau A, B, C | Fermeture de M0, M2, M3, M4, M5, M6 | Check-lists préparées dans `docs/device-tests/` |
| Recherche d'antériorité de marque pour « Unbot » | Publication | Nom Unbot, identifiant `dev.unbot.app` |
| Confirmation de la licence | Publication | Apache-2.0 (code), CC BY 4.0 (assets) |
| Hébergeur de staging et de production | Test de charge M6 | Docker Compose en local |
| Direction artistique des robots | Rien | Annexe C |
| Relecture juridique de la politique de confidentialité | Publication sur les stores | Brouillon |
| Responsable de traitement, contact, pays d'hébergement, durées de conservation des journaux et sauvegardes, langue qui fait foi, réponses App Privacy, Data safety et questionnaires d'âge (`docs/privacy.md`, `docs/store/`) | Publication | Champs `[À COMPLÉTER]` |
| Page web de demande de suppression de compte (exigée par Google Play) et URL de la politique | Publication sur Google Play | Aucune |
| Module `com.unity.modules.unityanalytics` tiré par AR Foundation et ARCore : le retirer ou le neutraliser | Publication (règle « aucun SDK d'analyse ») | Présent, non utilisé |
| Lien `https` vérifié (Universal Links, App Links) pour le QR d'escouade : exige un domaine (ADR 0011) | Rien | Schéma `unbot://`, jeton à usage unique de 2 min |
| Retard d'interpolation de 200 ms au lieu de 150 ms si le test sur appareil mesure plus de 5 % d'images extrapolées (ADR 0010, écart à la section 5) | Rien avant le test sur appareil | 150 ms |
| Feuille de partage du système pour l'export et détection des écouteurs (greffons natifs) | Rien | Export affiché et copiable ; tirs toujours à volume réduit |
| Liens App Store et Google Play pour « mettre à jour » | Publication | Bouton inactif |
| Relecteur humain distinct pour les environnements `release` et `store-upload` (les agents utilisent un jeton du propriétaire du dépôt) | Toute release | Aucun secret de signature ou d'envoi à créer avant |
| Sel de la menace en production (`UNBOT_THREAT_SALT`, au moins 32 octets) et `UNBOT_ENV` | Mise en production | Valeurs de développement refusées hors développement |
| Liste des termes refusés et bornes du pseudonyme (3 à 20 caractères) | Publication | Proposition de l'agent |
| `social.apple.bundle_id` dans la configuration de Nakama | Connexion Apple | Non configurée |
| Shader d'occlusion du niveau C et vues Unity : première compilation | Tout le client | Écrit sans éditeur |

## Environnement de l'orchestrateur

L'orchestration tourne en session cloud Claude Code, relancée avec `claude --cloud "$(cat tools/orchestrator-prompt.txt)"`. `tools/cloud-setup.sh` installe `dotnet`, `buf`, `golangci-lint`, `gitleaks` et `git-lfs` ; vérifié le 2026-12-01 dans un conteneur Ubuntu 24.04 neuf (.NET 10.0.404, buf 1.75.0, golangci-lint 2.15.0, gitleaks 8.30.1, git-lfs 3.4.1). Unity ne se vérifie que par la CI.

Constaté le 2026-12-01 en session cloud : `https://dot.net/v1/dotnet-install.sh` redirige vers un hôte refusé par le proxy, donc `cloud-setup.sh` laisse `dotnet` manquant. Contournement : `apt-get install -y dotnet-sdk-10.0` (10.0.115). Correction du script confiée au lot `tools/check.sh`. Docker fonctionne après un `dockerd` lancé à la main.

Méthode de travail, cadre commun des briefs et pièges de l'environnement : `docs/orchestration/`. Le conteneur a redémarré une fois le 2026-12-02 pendant quatre lots ; leur travail en cours a été sauvé depuis les worktrees et les agents relancés.

## Décisions prises

- ADR 0007, `streak_ended` s'applique aussi à une rencontre redélivrée : `docs/adr/0007-streak-ended-et-redelivrance.md`.
- ADR 0006, mort hors connexion (`streak_ended`) et règles fixées à la clôture de M1 : `docs/adr/0006-mort-hors-connexion-et-cloture-de-m1.md`.
- ADR 0005, règlement des rencontres : vérité en SQL, effets dérivés rejouables, demande idempotente : `docs/adr/0005-reglement-des-rencontres-en-sql.md`.
- ADR 0004, règle d'intégration de la profondeur, écart à l'annexe E (remplace les points 10 et 11 de l'ADR 0003) : `docs/adr/0004-regle-d-integration-de-la-profondeur.md`.
- ADR 0003, interprétations retenues pour l'IA des robots (annexe B) et la grille d'occupation (annexe E) : `docs/adr/0003-ia-des-robots-et-grille.md`.
- ADR 0002, valeurs absentes de la spec ajoutées à `balance/` (vie à la relève 50, nouvelle tentative de placement 1 s, portée de tir 200 m) et règles fixées pendant M1 : `docs/adr/0002-valeurs-absentes-de-la-spec.md`.
- ADR 0001, contrats initiaux : `docs/adr/0001-contrats-initiaux.md`. Trois valeurs d'équilibrage que la spec ne chiffre pas y sont posées par défaut.
