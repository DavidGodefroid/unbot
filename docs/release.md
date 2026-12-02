# Release : procédure humaine

> **AVERTISSEMENT, à régler avant tout le reste.** Le relecteur requis des environnements `release` et `store-upload` doit être **un compte GitHub humain que les agents ne détiennent pas**. Les agents de développement travaillent avec un jeton du **propriétaire du dépôt** : tout ce que ce compte peut faire, un agent peut le faire (pousser un tag, relancer un workflow, et approuver un déploiement si ce compte est relecteur). Tant que ce point n'est pas réglé, soit par un relecteur distinct (second compte humain, avec double authentification, dont aucun agent n'a de jeton), soit par des jetons d'agents sans `actions: write` ni droit d'approuver un déploiement, **aucun secret de signature ou d'envoi ne doit être créé**.

Chaîne : `.github/workflows/release.yml`, scripts `tools/release/`, voies `tools/fastlane/Fastfile`. **État : jamais exécutée avec des secrets** (ni licence Unity en CI, ni comptes Apple et Google, ni certificats). Rien de ce qui suit n'a été observé sur GitHub ; ce document dit ce que le code attend.

## Ce que fait la chaîne

| Lancement | Résultat |
|---|---|
| Tag `vX.Y.Z` poussé sur un commit de `main` | Seule release réelle. Contrôles (`tools/check.sh all`), puis builds **signés** dans l'environnement `release` (approbation humaine), `SHA256SUMS.txt` dans une release GitHub **en brouillon**, puis, dans la **même exécution** et après une **seconde** approbation (environnement `store-upload`), envoi de ces binaires-là vers la piste interne Play (en brouillon) et TestFlight (sans testeurs externes ni revue). |
| « Run workflow » à la main (`workflow_dispatch`), sur une branche ou un tag | **Toujours un essai à blanc** : aucune entrée, aucune signature, aucun envoi, aucune release. |

Les envois ne reconstruisent rien : ils prennent les artefacts signés de l'exécution du tag et les vérifient contre `SHA256SUMS.txt` (`tools/release/verify-sums.sh`). Aucune voie ne publie sur un store, ne soumet en revue ni ne publie la release GitHub : ces gestes restent humains.

## Avant la première release

### 1. Fusionner la pile d'un seul tenant

Fusionner **#458, #462, #459, #460 d'affilée**, dans cet ordre, **sans poser de tag entre deux**. Les états intermédiaires ne sont pas des chaînes de release cohérentes (par exemple, après #459 seule, la signature existe sans brouillon ni envoi). Cette page (`docs/release.md`) peut être fusionnée avant ou après, mais avant la création de tout secret.

### 2. Régler l'avertissement ci-dessus

Créer ou désigner le compte relecteur humain, l'inviter comme collaborateur du dépôt (un relecteur doit avoir au moins l'accès en lecture). Ne jamais donner son jeton à un agent ni à un outil.

### 3. Environnements

Dans *Settings → Environments*, créer **deux** environnements, `release` (signature) et `store-upload` (envoi), réglés de la même façon :

- **Required reviewers** : le compte relecteur humain du point 2 (pas le propriétaire si les agents utilisent son jeton).
- **Prevent self-review** : coché. La personne qui a déclenché l'exécution (qui a poussé le tag) ne peut pas l'approuver. Conséquence voulue : un tag poussé par un agent avec le jeton du propriétaire ne peut être approuvé que par le relecteur distinct.
- **Allow administrators to bypass configured protection rules** : **décoché**.
- **Deployment branches and tags** : *Selected branches and tags*, une seule règle de type **Tag**, motif `v*`. Aucune règle de branche.

`tools/release/require-approval.sh` relit ces réglages par l'API au début de chaque job qui lit un secret de signature ou d'envoi et **arrête le job** si l'un manque. Il ne peut pas vérifier que le relecteur n'est pas détenu par un agent : c'est le point 2.

GitHub crée un environnement sans aucune règle quand un workflow le cite pour la première fois : créer les deux environnements **avant** de pousser un tag. Le script refuserait de toute façon, mais l'environnement existerait vide.

### 4. Protection des tags et de `main`

Dans *Settings → Rules → Rulesets* :

- **Tags `v*`** (*New tag ruleset*, cible `v*`) : *Restrict updates*, *Restrict deletions*, *Block force pushes*. Un tag de release ne doit jamais bouger ni disparaître.
- **`main`** (*New branch ruleset*) : *Require a pull request before merging*, *Require status checks to pass* (CI de `CLAUDE.md`), *Block force pushes*, *Restrict deletions*.

Ces règles ne remplacent pas le point 2 : le propriétaire, donc un agent avec son jeton, peut figurer dans les contournements. La barrière réelle est l'approbation par un compte distinct.

### 5. Secrets GitHub

**Uniquement au niveau des environnements, jamais au niveau du dépôt** (*Settings → Environments → <nom> → Environment secrets*). Un secret du dépôt serait lisible par tout job de tout workflow, sans approbation. Ne créer aucun secret avant les points 2 à 4.

| Environnement | Secret | Contenu |
|---|---|---|
| `release` | `ANDROID_KEYSTORE_BASE64` | Keystore d'envoi Play, en base64 |
| `release` | `ANDROID_KEYSTORE_PASS`, `ANDROID_KEYALIAS_NAME`, `ANDROID_KEYALIAS_PASS` | Mot de passe du keystore, alias et mot de passe de la clé |
| `release` | `IOS_DISTRIBUTION_P12_BASE64`, `IOS_DISTRIBUTION_P12_PASSWORD` | Certificat « Apple Distribution » (.p12) en base64 et son mot de passe |
| `release` | `IOS_PROVISIONING_PROFILE_BASE64` | Profil App Store de l'identifiant de `tools/app-config.json`, en base64 |
| `release` | `APPLE_TEAM_ID` | Identifiant d'équipe Apple |
| `store-upload` | `PLAY_SERVICE_ACCOUNT_JSON` | Clé JSON d'un compte de service Play Console limité à l'envoi sur la piste interne |
| `store-upload` | `APPSTORE_KEY_ID`, `APPSTORE_ISSUER_ID`, `APPSTORE_KEY_P8` | Clé d'API App Store Connect (rôle le plus faible permettant l'envoi TestFlight) et contenu du `.p8` |

Seule exception, déjà utilisée par `client.yml` : la licence Unity (`UNITY_LICENSE` ou `UNITY_SERIAL`, `UNITY_EMAIL`, `UNITY_PASSWORD`) est un secret **du dépôt**. Elle ne signe ni n'envoie rien.

`tools/release/require-env.sh` vérifie chaque secret avant usage et nomme ceux qui manquent, jamais leur valeur. Il masque ligne à ligne les valeurs multilignes, sauf les lignes de moins de 8 caractères : ne jamais afficher un secret, même en partie.

## Faire une release

1. **Version** : une PR met `bundleVersion` de `client/ProjectSettings/ProjectSettings.asset` à `X.Y.Z`, plus grand que **tous** les tags `vX.Y.Z` existants. Elle est fusionnée sur `main`.
2. **Essai à blanc** : *Actions → release → Run workflow* sur `main`. Lire le résumé : version, changelog, contrôles, builds non signés (ou « builds sautés » sans licence Unity).
3. **Tag** : `git tag -a vX.Y.Z <commit de main> -m "Unbot X.Y.Z"` puis `git push origin vX.Y.Z`.
4. **Approbation `release`** : les jobs `android` et `ios` attendent. Le relecteur vérifie que `gate` et `checks` sont verts et que la version est la bonne, puis approuve.
5. **Brouillon** : `draft-release` crée la release en brouillon avec le changelog et `SHA256SUMS.txt`. Les binaires n'y sont pas joints.
6. **Approbation `store-upload`** dans les **24 heures** : les artefacts signés expirent après un jour. Passé ce délai, les envois échouent au téléchargement et il faut une nouvelle version (nouveau tag plus grand). Pour ne rien envoyer, rejeter le déploiement.
7. **Après l'envoi** : déployer à la main le brouillon de la piste interne dans Play Console ; ajouter à la main les testeurs internes dans TestFlight ; publier à la main la release GitHub quand c'est voulu.

Relancer un job échoué (*Re-run failed jobs*) reprend les artefacts de la même exécution tant qu'ils n'ont pas expiré. Avec *Prevent self-review*, celui qui relance devient probablement le demandeur et ne peut plus approuver : supposition, non vérifiée ici. Faire relancer par le compte qui a poussé le tag.

## Refus prévus

| Refus | Où |
|---|---|
| Tag qui n'est pas exactement `vX.Y.Z` | `tools/release/version.sh` |
| Tag différent de `bundleVersion` du projet | `version.sh` |
| Tag pas strictement plus grand que **tous** les tags `vX.Y.Z` du dépôt (retour en arrière compris) | `version.sh` |
| Numéro d'exécution hors de 1 à 2 100 000 000 (`versionCode` de Play) | `version.sh` |
| Commit du tag absent de `origin/main` ; release réelle dans un fork | job `gate` |
| Release réelle sans licence Unity | job `gate` |
| `tools/check.sh all` en échec (gitleaks et licences d'assets compris) | job `checks` |
| Environnement sans relecteur requis, avec auto-approbation, avec contournement par les administrateurs, ou ouvert à autre chose que des tags `v*` | `tools/release/require-approval.sh`, en tête de `android`, `ios`, `upload-android`, `upload-ios` |
| Secret manquant | `tools/release/require-env.sh` |
| Release du tag déjà publiée ; plusieurs releases du même tag | `tools/release/release-state.sh`, au brouillon et avant chaque envoi |
| Binaire absent de `SHA256SUMS.txt`, en double ou d'empreinte différente | `tools/release/verify-sums.sh` |
| Artefacts expirés (plus d'un jour) | téléchargement des jobs d'envoi |

Le texte des commits est neutralisé dans le changelog (`@`, `<`, `&`) : aucune mention, aucune balise.

## Question ouverte pour l'humain

**Garder ou non des binaires signés téléchargeables ?** Le dépôt est public : d'après la documentation GitHub (non vérifié ici), les artefacts d'un dépôt public se téléchargent par toute personne connectée à GitHub. La chaîne réduit l'exposition (artefacts signés conservés **un jour**, noms neutres `out-android` et `out-ios`, jamais joints à la release), mais pendant ce jour un AAB et une IPA signés, non publiés, sont téléchargeables. Choix possibles :

1. Garder ce fonctionnement (défaut actuel).
2. Signer et envoyer dans le même job, sans artefact signé : la seconde approbation (`store-upload`) devrait alors précéder la signature.
3. Rendre le dépôt privé, ou tenir les releases dans un dépôt privé distinct.

Autres décisions humaines : le délai de 24 heures entre les deux approbations convient-il ; qui est le relecteur distinct.

## Non vérifié

- Aucune exécution de `release.yml` avec des secrets, aucune voie fastlane lancée.
- Réponses réelles de l'API des environnements sur ce dépôt (champ `can_admins_bypass` compris) : lues dans la documentation et les clients de l'API, pas observées.
