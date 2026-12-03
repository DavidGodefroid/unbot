# Versions figées

Ce fichier fige les versions exactes de toute la chaîne (spec, sections 3 et 7). Avant d'utiliser une API d'AR Foundation, de Nakama ou de H3, lis la documentation de la version indiquée ici, pas celle de la dernière version en ligne.

- Date de consultation de toutes les sources : **2026-12-01**.
- Colonne « Confiance » : `confirmée` signifie que la valeur a été lue ce jour dans une source primaire (dépôt officiel au tag, registre de paquets, Docker Hub). `non confirmée : raison` signifie qu'elle ne l'a pas été ; ne la traite pas comme acquise.
- Limite de cette session : `unity.com`, `docs.unity3d.com`, `packages.unity.com`, `openupm.com`, `heroiclabs.com`, `h3geo.org`, `buf.build`, `go.dev`, `developers.google.com` et l'API GitHub des dépôts tiers n'étaient pas joignables. Les sources utilisées sont donc `raw.githubusercontent.com` (fichiers lus au tag), `proxy.golang.org`, `api.nuget.org`, `hub.docker.com` et `rubygems.org`. Tout ce qui dépend du registre Unity est signalé.
- Une version ne change que par une PR sur ce fichier, relue par l'orchestrateur.

## Moteur et paquets Unity

| Élément | Version | Source | Consultée le | Confiance |
|---|---|---|---|---|
| Éditeur Unity 6.3 LTS | `6000.3.29f1` | Tag `6000.3.29f1` de <https://github.com/Unity-Technologies/UnityCsReference> (le tag `6000.3.30f1` n'existe pas) ; images `unityci/editor:*-6000.3.29f1-*` publiées le 2026-11-19 sur <https://hub.docker.com/r/unityci/editor/tags> | 2026-12-01 | confirmée pour l'existence et la disponibilité en CI. « Dernière corrective » : non confirmée sur unity.com (hôte injoignable), déduite de l'absence de tag et d'image `6000.3.30f1` |
| Changeset de l'éditeur | inconnu | <https://unity.com/releases/editor/whats-new/6000.3.29> (lien `unityhub://`) | 2026-12-01 | non confirmée : unity.com injoignable, aucune autre source primaire trouvée. Non requis par GameCI en mode image Docker, requis pour une installation par Unity Hub en ligne de commande |
| `com.unity.xr.arfoundation` | `6.3.5` (2026-05-11) | `Packages/manifest.json` de la branche `6.3` de <https://github.com/Unity-Technologies/arfoundation-samples> (branche désignée « Unity 6.3 LTS » par son README) ; `CHANGELOG.md` du paquet au tag `6.3.5` lu sur le miroir <https://github.com/needle-mirror/com.unity.xr.arfoundation> | 2026-12-01 | confirmée pour 6.3.5. Existence d'un 6.3.6 ou plus : non confirmée, registre Unity injoignable (aucun tag 6.3.6 à 6.3.12 sur le miroir) |
| `com.unity.xr.arkit` | `6.3.5` (2026-05-11) | Même manifeste ; miroir <https://github.com/needle-mirror/com.unity.xr.arkit> au tag `6.3.5` | 2026-12-01 | idem AR Foundation |
| `com.unity.xr.arcore` | `6.3.5` (2026-05-11) | Même manifeste ; miroir <https://github.com/needle-mirror/com.unity.xr.arcore> au tag `6.3.5` | 2026-12-01 | idem AR Foundation |
| XR Simulation | incluse dans `com.unity.xr.arfoundation` 6.3.5 | `Documentation~/xr-simulation/simulation.md` du paquet au tag `6.3.5` (miroir ci-dessus) | 2026-12-01 | confirmée : pas de paquet séparé à installer |
| `com.unity.xr.management` | minimum `4.4.0` (dépendance déclarée par AR Foundation 6.3.5) ; version à retenir : celle que résout l'éditeur | `package.json` d'AR Foundation au tag `6.3.5` (miroir). Dernière vue sur le miroir <https://github.com/needle-mirror/com.unity.xr.management> : `4.7.0` (2026-07-02) | 2026-12-01 | non confirmée : registre Unity injoignable, miroir tiers seulement |
| `com.unity.render-pipelines.universal` (URP) | `17.3.0` | `package.json` sur la branche `6000.3/staging` de <https://github.com/Unity-Technologies/Graphics> (`"unity": "6000.3"`) ; manifeste de la branche `6.3` d'arfoundation-samples | 2026-12-01 | confirmée (paquet lié à l'éditeur 6000.3) |
| `com.unity.inputsystem` | `1.20.1` (2026-10-05) | `CHANGELOG.md` de <https://github.com/Unity-Technologies/InputSystem> (branche `develop`), `"unity": "6000.0"`. La branche `6.3` d'arfoundation-samples utilise `1.19.0` | 2026-12-01 | confirmée dans le dépôt officiel ; disponibilité dans le registre Unity non vérifiée. Repli : `1.19.0` |
| `com.unity.test-framework` | celle que fournit l'éditeur 6000.3.29f1 | Dernière vue sur le miroir <https://github.com/needle-mirror/com.unity.test-framework> : `1.4.6` (2025-02-03), probablement en retard | 2026-12-01 | non confirmée : registre et documentation Unity injoignables |
| `com.unity.burst` | minimum `1.8.29` ; version à retenir : celle que résout l'éditeur | Dépendance déclarée par `com.unity.collections` 2.6.8 et 2.7.1 (miroir) | 2026-12-01 | non confirmée : aucune source primaire joignable pour la dernière 1.8.x |
| `com.unity.collections` | `2.6.8` (2026-07-10, Unity 2022.3+) ou `2.7.1` (2026-09-08, Unity 6000.0+) ; version à retenir : celle que résout l'éditeur | `CHANGELOG.md` et `package.json` sur le miroir <https://github.com/needle-mirror/com.unity.collections> | 2026-12-01 | non confirmée : miroir tiers seulement |
| `com.unity.mathematics` | `1.3.3` | Manifeste de la branche `6.3` d'arfoundation-samples | 2026-12-01 | confirmée |
| VContainer | `1.19.0` (MIT) | `package.json` au tag `1.19.0` et README de <https://github.com/hadashiA/VContainer> | 2026-12-01 | confirmée |
| UniTask | `2.5.11` (MIT) | `package.json` au tag `2.5.11` et README de <https://github.com/Cysharp/UniTask> | 2026-12-01 | confirmée |
| SDK Unity Nakama | `3.23.0` (2026-11-08), embarque Nakama .NET 3.23.0, Unity 2022.3+ | `Packages/Nakama/package.json` et `CHANGELOG.md` au tag `v3.23.0` de <https://github.com/heroiclabs/nakama-unity> | 2026-12-01 | confirmée |

Règle pour les lignes « celle que résout l'éditeur » : l'agent `ar-client` qui crée le projet avec 6000.3.29f1 recopie ici les versions exactes de `client/Packages/packages-lock.json`, dans la même PR que le projet. D'ici là, personne ne suppose une API de ces paquets.

### Installation des paquets tiers

Par URL Git dans `client/Packages/manifest.json`, sans registre supplémentaire :

```json
"jp.hadashikick.vcontainer": "https://github.com/hadashiA/VContainer.git?path=VContainer/Assets/VContainer#1.19.0",
"com.cysharp.unitask": "https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask#2.5.11",
"com.heroiclabs.nakama-unity": "https://github.com/heroiclabs/nakama-unity.git?path=/Packages/Nakama#v3.23.0"
```

Les deux premières URL sont celles des README officiels. La troisième est construite d'après l'emplacement du `package.json` au tag `v3.23.0` : à valider à la première installation. OpenUPM (`openupm add jp.hadashikick.vcontainer`, `openupm add com.cysharp.unitask`) est l'alternative documentée par les README, mais ajoute un registre tiers et n'a pas pu être consultée.

## Backend

| Élément | Version | Source | Consultée le | Confiance |
|---|---|---|---|---|
| Serveur Nakama | `3.42.0` (2026-11-03), image `heroiclabs/nakama:3.42.0`, digest `sha256:009bfadc8264e4c4e82f1c1bd8b800a74e4dfeb03be59e0faab79117d394cfb8` | <https://hub.docker.com/r/heroiclabs/nakama/tags> ; `CHANGELOG.md` au tag `v3.42.0` de <https://github.com/heroiclabs/nakama> ; <https://proxy.golang.org/github.com/heroiclabs/nakama/v3/@latest> | 2026-12-01 | confirmée. Le miroir `registry.heroiclabs.com/heroiclabs/nakama:3.42.0` n'a pas été consulté |
| `github.com/heroiclabs/nakama-common` | `v1.49.0` | `go.mod` de Nakama au tag `v3.42.0` ; <https://proxy.golang.org/github.com/heroiclabs/nakama-common/@latest> | 2026-12-01 | confirmée |
| Go utilisé pour construire Nakama 3.42.0 | `1.27.3` | `build/Dockerfile` (`FROM golang:1.27.3-bookworm`), `go.mod` (`go 1.27.3`) et CHANGELOG (« Build with Go 1.27.3 ») au tag `v3.42.0` | 2026-12-01 | confirmée |
| Image de construction du module | `heroiclabs/nakama-pluginbuilder:3.42.0`, digest `sha256:5d4a0016e6b0ef41cb459b90b853c75d0d55af7196b389ca6774b6675c19053b` | <https://hub.docker.com/r/heroiclabs/nakama-pluginbuilder/tags> ; `build/pluginbuilder/Dockerfile` au tag `v3.42.0` (`golang:1.27.3-bookworm`) | 2026-12-01 | confirmée |
| `google.golang.org/protobuf` (module Go) | `v1.36.12` | `go.mod` de Nakama `v3.42.0` et de nakama-common `v1.49.0` ; <https://proxy.golang.org/google.golang.org/protobuf/@latest> | 2026-12-01 | confirmée (c'est aussi la dernière version publiée) |
| PostgreSQL | `16.16`, image `postgres:16.16-bookworm`, digest `sha256:cd0e9518bda5f2ea667ff84d22795d089720c883f288e215d97ce57437e8ef37` | <https://hub.docker.com/_/postgres/tags> (le tag `16` pointe sur 16.16) | 2026-12-01 | confirmée |
| Prometheus | `v3.16.0`, image `prom/prometheus:v3.16.0`, digest `sha256:e04987641b57704f408e31f6373ba4138ecf27cb4a165d24aabb6c38fddd0f06` | <https://hub.docker.com/r/prom/prometheus/tags> (`latest` a le même digest ; `v3.17.0-rc.0` est une préversion) | 2026-12-01 | confirmée |
| Grafana | `13.3.2`, image `grafana/grafana:13.3.2`, digest `sha256:81556409ba48b2b922e0adb69a2511337d8ba7578f11962eefa6149a2d815101` | <https://hub.docker.com/r/grafana/grafana/tags> (`latest` a le même digest) | 2026-12-01 | confirmée |
| Exportateur PostgreSQL | `v0.21.1`, image `prometheuscommunity/postgres-exporter:v0.21.1`, digest `sha256:3b8e05a84282cd1199ad2fb6c66f362738bf4c68c1547d8f4226a34a7dd6d8d7` | <https://hub.docker.com/r/prometheuscommunity/postgres-exporter/tags> (relevé par le lot #24) | 2026-11-18 | digest relevé localement, correspondance au registre non confirmée |
| H3 côté Go | `github.com/uber/h3-go/v4` `v4.6.0` (2026-11-19, suit H3 4.6.0, Apache-2.0, `go 1.24`) | <https://proxy.golang.org/github.com/uber/h3-go/v4/@latest> ; README et CHANGELOG au tag `v4.6.0` de <https://github.com/uber/h3-go> | 2026-12-01 | confirmée. Attention : depuis 4.6.0 la bibliothèque est en Go pur, sans cgo (voir « Points à trancher ») |
| H3 côté C# | `pocketken.H3` `4.5.0.1` (2026-07-14, portage de H3 4.5.0, Apache-2.0, cibles `netstandard2.0`, `netstandard2.1`, `net8.0`, `net10.0`) ; dépendance `NetTopologySuite` `2.6.0` (BSD-3-Clause) | <https://api.nuget.org/v3-flatcontainer/pocketken.h3/index.json> ; nuspec 4.5.0.1 ; README, `CHANGES.md`, `LICENSE` et `H3.csproj` de <https://github.com/pocketken/H3.net> | 2026-12-01 | confirmée pour la version, la licence et les cibles. Compatibilité IL2CPP : non confirmée, le README dit seulement « should be IL2CPP/AOT friendly » |
| Client Go Nakama (test de charge) | aucun client officiel | `github.com/heroiclabs/nakama-go` introuvable sur <https://proxy.golang.org> ; le client tiers `github.com/ascii8/nakama-go` est en `v0.8.7` (2024-04-23) | 2026-12-01 | confirmée (absence). Voir « Points à trancher » |

Contraintes de construction du module Go (`server/`) :

- Le module se compile avec **Go 1.27.3 exactement** et `github.com/heroiclabs/nakama-common v1.49.0`. Toute dépendance partagée avec le serveur doit avoir la même version que dans le `go.mod` de Nakama `v3.42.0`, en premier lieu `google.golang.org/protobuf v1.36.12`.
- La voie sûre est de construire le `.so` dans `heroiclabs/nakama-pluginbuilder:3.42.0` et de le charger dans `heroiclabs/nakama:3.42.0`. Monter Nakama impose de changer les deux tags et nakama-common dans la même PR.
- Go installé dans cette session : `1.24.7`. Il ne peut pas compiler ce module. `go test` en local demande Go 1.27.3 (toolchain `go1.27.3` présente sur `proxy.golang.org/golang.org/toolchain`, image `golang:1.27.3-bookworm` présente sur Docker Hub). La dernière 1.27 publiée est `1.27.4` : ne pas l'utiliser pour le module tant que Nakama est construit en 1.27.3.

## Protobuf

| Élément | Version | Source | Consultée le | Confiance |
|---|---|---|---|---|
| `Google.Protobuf` (NuGet, C#) | `3.36.2` (2026-09-17, BSD-3-Clause), cibles `netstandard2.0` et `net8.0` ; dépendances en `netstandard2.0` : `System.Memory` 4.5.3, `System.Runtime.CompilerServices.Unsafe` 4.5.2 | <https://api.nuget.org/v3-flatcontainer/google.protobuf/index.json> et nuspec 3.36.2 | 2026-12-01 | confirmée pour la version et les cibles (`3.37.0-rc3` et `4.0.0-rc2` sont des préversions, à ne pas prendre). Fonctionnement sous IL2CPP : non confirmée, à tester en build |
| `protoc` | `36.2` (génère le C# pour `Google.Protobuf` 3.36.2) | `version.json` au tag `v36.2` de <https://github.com/protocolbuffers/protobuf> | 2026-12-01 | confirmée |
| `google.golang.org/protobuf` | `v1.36.12` (2026-08-10) | <https://proxy.golang.org/google.golang.org/protobuf/@latest> | 2026-12-01 | confirmée, imposée par Nakama 3.42.0 |
| `protoc-gen-go` | `v1.36.12` (`google.golang.org/protobuf/cmd/protoc-gen-go`, même module) | idem | 2026-12-01 | confirmée |
| buf | `1.75.0` (2026-10-21), installée ici | <https://proxy.golang.org/github.com/bufbuild/buf/@latest> ; `buf --version` | 2026-12-01 | confirmée |

Le code C# généré doit l'être par `protoc` 36.x pour correspondre au runtime 3.36.x. La génération se fait avec des plug-ins locaux (`protoc` 36.2 et `protoc-gen-go` v1.36.12) : les plug-ins distants de buf enverraient les `.proto` à un service tiers.

## Outils

| Élément | Version | Source | Consultée le | Confiance |
|---|---|---|---|---|
| SDK .NET | `10.0.115` (runtime `10.0.15`), installé ici | `dotnet --version`, `dotnet --list-runtimes` ; dernière 10.0.x des paquets `Microsoft.NETCore.App.Ref` (10.0.15) et `Microsoft.Net.Sdk.Compilers.Toolset` (10.0.115) sur <https://api.nuget.org> | 2026-12-01 | confirmée |
| xUnit | **`xunit` `2.9.3`** retenue (voir « Décisions de l'orchestrateur ») ; `xunit.v3` `4.0.3` existe (2026-11-09, Apache-2.0, cibles `net8.0` et `net472`) | <https://api.nuget.org/v3-flatcontainer/xunit.v3/index.json> et nuspec | 2026-12-01 | confirmée. La ligne v2 (`xunit` 2.9.3) n'a plus de nouvelle version |
| `xunit.runner.visualstudio` | **`3.1.5`** retenue ; `4.0.1` existe (2026-10-09) | <https://api.nuget.org/v3-flatcontainer/xunit.runner.visualstudio/index.json> | 2026-12-01 | confirmée |
| `Microsoft.NET.Test.Sdk` | `18.12.0` (2026-11-11) | <https://api.nuget.org/v3-flatcontainer/microsoft.net.test.sdk/index.json> | 2026-12-01 | confirmée |
| coverlet | `coverlet.collector` `10.1.1` (2026-11-15, MIT) ; `coverlet.msbuild` `10.1.1` | <https://api.nuget.org/v3-flatcontainer/coverlet.collector/index.json> | 2026-12-01 | confirmée pour la version. Combinaison avec xunit.v3 4.x : non confirmée (voir « Points à trancher ») |
| Go | `1.27.3` | Voir Backend | 2026-12-01 | confirmée. Installé ici : 1.24.7, insuffisant |
| golangci-lint | `v2.15.0` (2026-10-16), construit avec Go 1.27.0 selon son workflow de release | <https://proxy.golang.org/github.com/golangci/golangci-lint/v2/@latest> ; `.github/workflows/release.yml` au tag `v2.15.0` | 2026-12-01 | confirmée. Installé ici : 2.5.0 construit avec Go 1.25.1, qui ne peut pas analyser un module `go 1.27` |
| gitleaks (CLI) | `v8.30.1` (2026-02-21, MIT) | <https://proxy.golang.org/github.com/zricethezav/gitleaks/v8/@latest> ; `LICENSE` au tag de <https://github.com/gitleaks/gitleaks> | 2026-12-01 | confirmée |
| fastlane | `2.242.0` (2026-11-16, MIT), Ruby 3.2.0 ou plus | <https://rubygems.org/api/v1/gems/fastlane.json> | 2026-12-01 | confirmée |
| Xcode | 26.0 ou plus | `Documentation~/index.md` de `com.unity.xr.arkit` au tag `6.3.5` : « You must use Xcode 26.0 or newer » | 2026-12-01 | confirmée (lue sur le miroir du paquet). Version exacte du runner macOS : à figer par `devops` |

## CI

| Élément | Version | Source | Consultée le | Confiance |
|---|---|---|---|---|
| `actions/checkout` | `v7.0.1` (2026-07-17), MIT | `package.json` et `action.yml` au tag de <https://github.com/actions/checkout> ; liste de tags via `proxy.golang.org` | 2026-12-01 | confirmée |
| `actions/setup-dotnet` | `v6.1.0`, MIT | `package.json` de `main` et `action.yml` au tag de <https://github.com/actions/setup-dotnet> | 2026-12-01 | confirmée |
| `actions/setup-go` | `v7.1.0`, MIT | `package.json` de `main` et `action.yml` au tag de <https://github.com/actions/setup-go> | 2026-12-01 | confirmée |
| `bufbuild/buf-action` | `v1.7.0`, Apache-2.0 ; fixer l'entrée `version: 1.75.0` | `package.json` de `main` et `action.yml` au tag de <https://github.com/bufbuild/buf-action> | 2026-12-01 | confirmée |
| `game-ci/unity-test-runner` | `v4.4.0`, MIT (une `v5.0.0-beta.1` existe) | `action.yml` au tag de <https://github.com/game-ci/unity-test-runner> ; liste de tags via `proxy.golang.org` | 2026-12-01 | confirmée |
| `game-ci/unity-builder` | `v4.8.2` proposée ; `v5.0.1` (2026-09-01) et `v6.0.0` (2026-08-29) existent | `action.yml` aux tags de <https://github.com/game-ci/unity-builder> ; liste de tags via `proxy.golang.org` ; la documentation GameCI (`game-ci/documentation`, branche `main`) montre encore `@v4` | 2026-12-01 | non confirmée : le choix de la ligne majeure est à trancher (voir plus bas). Les tags eux-mêmes existent |
| Images GameCI | `unityci/editor:ubuntu-6000.3.29f1-android-4.0.0` (`sha256:da6dbb1ed342cd41488f526ed421505710af5633cd3950773317121b0bbcf4e4`), `-ios-4.0.0` (`sha256:35de7da75bfa5773e25eaebebe57ac787ebc1f1d9016fe9cfd6af883371cc087`), `-base-4.0.0` (`sha256:41e91f1929220bfe7eec1518c4ba22b749216ddc0bc33006141640945ad5a091`) | <https://hub.docker.com/r/unityci/editor/tags> | 2026-12-01 | confirmée |
| `gitleaks/gitleaks-action` | `v3.0.0` (2026-05-30) ; installe gitleaks 8.24.3 par défaut, fixer `GITLEAKS_VERSION: 8.30.1` | `action.yml`, `src/index.js` et README de <https://github.com/gitleaks/gitleaks-action> | 2026-12-01 | confirmée. Licence : voir ci-dessous |
| fastlane | `2.242.0` | Voir Outils | 2026-12-01 | confirmée |

Deux pièges relevés dans les `action.yml` :

- `unity-test-runner` v4.4.0 et `unity-builder` v4.8.2, v5.0.1 et v6.0.0 ont tous `containerRegistryImageVersion: '3'` par défaut, alors que les images `6000.3.29f1` n'existent qu'en version d'image 4. Il faut passer `containerRegistryImageVersion: 4` ou un `customImage` explicite.
- `unity-builder` v6.0.0 délègue à un binaire `game-ci/cli` téléchargé à l'exécution (`cliVersion: latest` par défaut) et ignore l'entrée `unityVersion`.

Licence de `gitleaks/gitleaks-action` : depuis la v2, l'action n'est plus sous MIT mais sous une licence propriétaire (`COMMERCIAL-LICENSE.txt`). D'après son README, aucune clé n'est requise pour les dépôts d'un compte personnel ; pour les dépôts d'une organisation, il faut une clé `GITLEAKS_LICENSE`, gratuite, obtenue par un formulaire qui demande nom, e-mail et société. Le dépôt est aujourd'hui sous un compte personnel, donc l'action est utilisable sans clé. Le CLI gitleaks, lui, est sous MIT et peut être lancé directement dans un job, ce qui évite la question.

## Versions minimales d'OS

| Élément | Valeur | Source | Consultée le | Confiance |
|---|---|---|---|---|
| iOS minimal exigé par ARKit XR Plug-in 6.3.5 | iOS 11.0 | `Documentation~/index.md` et `project-configuration-arkit.md` du paquet au tag `6.3.5` (miroir needle-mirror) | 2026-12-01 | confirmée (lue sur le miroir du paquet) |
| Profondeur d'environnement (occlusion) sur iOS | iOS 14 et appareil avec LiDAR | `Documentation~/arkit-occlusion.md` au tag `6.3.5` | 2026-12-01 | confirmée (idem) |
| Xcode minimal | 26.0 | `Documentation~/index.md` d'ARKit XR Plug-in 6.3.5 | 2026-12-01 | confirmée (idem) |
| iOS minimal exigé par Unity 6000.3 | inconnu | Valeur native (`GetiOSMinimumVersionString`) non lisible dans UnityCsReference ; documentation Unity injoignable | 2026-12-01 | non confirmée : docs.unity3d.com injoignable |
| Android minimal exigé par Unity 6000.3.29f1 | API 25 (les niveaux 23 et 24 sont marqués obsolètes « période de grâce », 22 et moins en erreur) | `Editor/Mono/PlayerSettingsAndroid.bindings.cs` au tag `6000.3.29f1` de UnityCsReference | 2026-12-01 | confirmée dans le code de référence ; non recoupée avec la documentation Unity |
| Android minimal exigé par ARCore XR Plug-in 6.3.5 | pas de chiffre dans la documentation du paquet : « varie selon la version du plug-in et de l'éditeur », contrôlé par Project Validation | `Documentation~/project-configuration-arcore.md` au tag `6.3.5` | 2026-12-01 | non confirmée : valeur à lire dans Project Validation à la création du projet |
| Configuration Android imposée par ARCore | IL2CPP et ARM64 ; OpenGLES3 ou Vulkan (avec URP et Vulkan : ajouter `ARCommandBufferSupportRendererFeature`) | même fichier | 2026-12-01 | confirmée (lue sur le miroir du paquet) |

**Conclusion** : rien de ce qui a pu être lu n'impose de relever les valeurs par défaut de l'annexe F. On garde **iOS 16** et **Android 10 (API 29)**, avec **Xcode 26.0 ou plus**. Trois vérifications restent ouvertes et se font à la création du projet par `ar-client` : le minimum iOS de Unity 6000.3, le minimum Android affiché par Project Validation d'ARCore, et la cible de déploiement iOS la plus basse acceptée par la version de Xcode retenue. Si l'une dépasse les valeurs par défaut, ce tableau est mis à jour dans la même PR.

## Liens de documentation par version

Ces hôtes n'étaient pas joignables depuis cette session : les URL suivent le schéma habituel de chaque site et n'ont pas été ouvertes. Les fichiers `Documentation~` des paquets, eux, ont été lus au tag.

| Sujet | URL |
|---|---|
| AR Foundation 6.3 | <https://docs.unity3d.com/Packages/com.unity.xr.arfoundation@6.3/manual/index.html> |
| XR Simulation (AR Foundation 6.3) | <https://docs.unity3d.com/Packages/com.unity.xr.arfoundation@6.3/manual/xr-simulation/simulation.html> |
| Apple ARKit XR Plug-in 6.3 | <https://docs.unity3d.com/Packages/com.unity.xr.arkit@6.3/manual/index.html> |
| Google ARCore XR Plug-in 6.3 | <https://docs.unity3d.com/Packages/com.unity.xr.arcore@6.3/manual/index.html> |
| Manuel Unity 6.3 | <https://docs.unity3d.com/6000.3/Documentation/Manual/index.html> |
| Sources des docs AR lues au tag `6.3.5` | <https://github.com/needle-mirror/com.unity.xr.arfoundation/tree/6.3.5/Documentation~>, <https://github.com/needle-mirror/com.unity.xr.arkit/tree/6.3.5/Documentation~>, <https://github.com/needle-mirror/com.unity.xr.arcore/tree/6.3.5/Documentation~> |
| Exemples AR Foundation pour Unity 6.3 | <https://github.com/Unity-Technologies/arfoundation-samples/tree/6.3> |
| Nakama, runtime Go | <https://heroiclabs.com/docs/nakama/server-framework/go-runtime/> |
| Nakama, interfaces Go de la version figée | <https://pkg.go.dev/github.com/heroiclabs/nakama-common@v1.49.0/runtime> |
| Nakama, journal des changements 3.42.0 | <https://github.com/heroiclabs/nakama/blob/v3.42.0/CHANGELOG.md> |
| SDK Unity Nakama 3.23.0 | <https://github.com/heroiclabs/nakama-unity/tree/v3.23.0> |
| h3-go v4.6.0 | <https://pkg.go.dev/github.com/uber/h3-go/v4@v4.6.0> et <https://github.com/uber/h3-go/blob/v4.6.0/README.md> |
| H3.net (pocketken.H3) | <https://github.com/pocketken/H3.net/blob/main/docs/basic-usage.md> |
| H3, table des résolutions | <https://h3geo.org/docs/core-library/restable> |
| GameCI | <https://game.ci/docs/github/getting-started> |

## Points à trancher

1. **Changeset Unity et confirmation de la dernière corrective.** Changeset de 6000.3.29f1 : `96d2fe17529c`, relevé le 2026-12-03 par le mainteneur dans l'API des releases Unity. Unity Hub 4.0.2 n'installe plus en ligne de commande : l'éditeur s'installe avec la CLI `unity` (<https://unity.com/install.sh>), par `unity install 6000.3.29f1 -c 96d2fe17529c -m android android-sdk-ndk-tools android-open-jdk`. Reste à confirmer que 6000.3.29f1 est la dernière corrective de 6.3 LTS. Les hôtes Unity sont à autoriser dans l'environnement de la session si l'on veut que les agents lisent la documentation figée.
2. **Paquets Unity résolus par l'éditeur** (`xr.management`, `test-framework`, Burst, Collections) : à recopier depuis `packages-lock.json` à la création du projet. Vérifier au même moment qu'il n'existe pas d'AR Foundation 6.3.6 ou plus.
3. **Go local.** L'environnement fournit Go 1.24.7 et golangci-lint 2.5.0 ; `server/` exige Go 1.27.3 et golangci-lint 2.15.0. `tools/cloud-setup.sh` et `tools/check.sh server` doivent les installer, ou passer par les images `golang:1.27.3-bookworm` et `heroiclabs/nakama-pluginbuilder:3.42.0`. Décision `devops`.
4. **h3-go 4.6.0 en Go pur.** La version 4.6.0 date de douze jours et remplace la liaison cgo par une réécriture en Go, validée par une suite de conformité contre la bibliothèque C (identité sur les index, 1e-12 degré sur les coordonnées). Elle contient aussi une rupture d'API (`DirectedEdge#Cells`). Option prudente : `v4.5.0` (2026-05-26, cgo, même version de H3 que la bibliothèque C#). Proposition : rester sur `v4.6.0`, car le projet n'utilise que la conversion latitude/longitude vers cellule, et couvrir par le test croisé du point 5.
5. **H3 côté C#.** Proposition : `pocketken.H3` 4.5.0.1, assembly `netstandard2.1` compilée (le README exclut l'usage en source dans Unity), avec `NetTopologySuite` 2.6.0. Reste à vérifier : build IL2CPP iOS et Android avec stripping, taille ajoutée par NetTopologySuite, mode de livraison des DLL dans `client/` (NuGetForUnity est un outil tiers de plus ; l'alternative est de déposer les DLL dans un dossier `Plugins` avec leur ligne de licence), et un test croisé qui compare, sur un jeu de coordonnées, l'index de résolution 9 produit en Go et en C#. Le portage suit H3 4.5.0 et h3-go suit H3 4.6.0 : l'indexation des cellules est censée être stable entre versions 4.x, ce que ce test doit prouver. Si IL2CPP pose problème, repli : porter dans `Game.Core` la seule fonction latitude/longitude vers cellule.
6. **xUnit v3 et couverture.** `xunit.v3` 4.0.3 repose sur Microsoft Testing Platform v2 ; `coverlet.collector` est un collecteur VSTest. La combinaison `xunit.v3` 4.0.3 + `xunit.runner.visualstudio` 4.0.1 + `Microsoft.NET.Test.Sdk` 18.12.0 + `coverlet.collector` 10.1.1 sous `dotnet test` (SDK 10.0.115) est à valider par un prototype jetable de `core-sim` avant d'écrire `tools/check.sh core`. Repli : `coverlet.msbuild` 10.1.1, ou `xunit` 2.9.3.
7. **Ligne majeure de `game-ci/unity-builder`.** v4 est celle de la documentation, v6 change d'architecture (binaire `game-ci/cli` téléchargé, `unityVersion` ignoré). Proposition : `v4.8.2` avec `containerRegistryImageVersion: 4`, à valider au premier build CI, qui dépend de la licence Unity.
8. **`gitleaks-action` ou CLI.** Proposition : lancer le CLI gitleaks 8.30.1 (MIT) dans un job, sans l'action sous licence propriétaire. Si le dépôt passe un jour sous une organisation, l'action exigerait une clé obtenue en donnant nom, e-mail et société : décision humaine.
9. **Test de charge.** Pas de client Go officiel. Proposition : écrire le client de charge avec les messages `api` et `rtapi` de `nakama-common` v1.49.0 sur HTTP et WebSocket, plutôt que dépendre du client tiers `ascii8/nakama-go`, inactif depuis 2024. Le choix de la bibliothèque WebSocket revient à `backend`.
10. **`Google.Protobuf` dans Unity.** Le paquet n'a pas de cible `netstandard2.1` : Unity charge l'assembly `netstandard2.0`, qui demande `System.Memory` et `System.Runtime.CompilerServices.Unsafe`. À vérifier au premier build IL2CPP (conflits d'assemblies, stripping) ; `Game.Core` reste en `netstandard2.1` et référence le paquet NuGet normalement.
11. **Image PostgreSQL.** `16.16-bookworm` est proposée ; le tag `16.16` sans suffixe pointe aujourd'hui sur la variante trixie (`sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a`). Sans importance fonctionnelle, à choisir une fois dans `server/docker-compose.yml`.

## Décisions de l'orchestrateur (2026-12-01)

Ces décisions tranchent les points ci-dessus qui pouvaient l'être sans l'humain. Elles priment sur les propositions des tableaux.

| Point | Décision | Observé |
|---|---|---|
| 3. Go local | Go `1.27.3` téléchargé par la seule ligne `go 1.27.3` de `server/go.mod` (une ligne `toolchain go1.27.3` identique est refusée par Go : « updates to go.mod needed », constaté) ; golangci-lint `v2.15.0`. Le `.so` se construit dans `heroiclabs/nakama-pluginbuilder:3.42.0` | `GOTOOLCHAIN=go1.27.3 go version` répond `go1.27.3` dans la session cloud ; `go.mod` de Nakama `v3.42.0` relu sur `proxy.golang.org` (`go 1.27.3`, nakama-common `v1.49.0`, protobuf `v1.36.12`) |
| 4. h3-go | `v4.6.0`, avec le test croisé Go / C# du point 5 | Version relue sur `proxy.golang.org` |
| 5. H3 côté C# | `pocketken.H3` `4.5.0.1` en DLL dans un dossier `Plugins`, sans NuGetForUnity. Repli si IL2CPP échoue : porter la conversion latitude/longitude vers cellule | Non observé : dépend du premier build Unity |
| 6. xUnit et couverture | `xunit` `2.9.3`, `xunit.runner.visualstudio` `3.1.5`, `Microsoft.NET.Test.Sdk` `18.12.0`, `coverlet.msbuild` `10.1.1` | `dotnet test` avec seuil de couverture exécuté sur `core/` avec le SDK 10.0.115 |
| 7. unity-builder | `v4.8.2` avec `containerRegistryImageVersion: 4` | Tags d'image `6000.3.29f1-android-4` relus sur Docker Hub ; build non observé (licence Unity) |
| 8. gitleaks | CLI `8.30.1` dans un job, pas l'action | — |
| 9. Test de charge | Client écrit avec `api` et `rtapi` de nakama-common | — |
| 11. PostgreSQL | `postgres:16.16-bookworm` | — |

Restent à l'humain : le point 1 (changeset Unity, accès aux hôtes de documentation Unity depuis la session cloud). Restent au premier projet Unity : les points 2 et 10.

## Compléments relevés à la mise en place de la CI (2026-12-01)

| Élément | Version | SHA du tag (`git ls-remote`) | Remarque |
|---|---|---|---|
| `game-ci/cli` | `v0.1.77` | `e4ccf5f4663e11377f4b7c08f74b7beb7815f30c` | Binaire téléchargé à l'exécution par `unity-test-runner` v4.4.0 lui aussi (pas seulement par `unity-builder` v6), figé par `cliVersion`. Pas de somme de contrôle : il recevra les identifiants Unity |
| `actions/upload-artifact` | `v7.0.2` | `cf430e030ddbb5b0abf93d22962f4752f3646cd9` | |
| `actions/download-artifact` | `v8.0.2` | `9000827ccba6bdab643e8b6fd33ac0654aef8333` | |
| `actions/checkout` | `v7.0.1` | `3d3c42e5aac5ba805825da76410c181273ba90b1` | |
| `actions/setup-dotnet` | `v6.1.0` | `0f4a354dd5547a28c70b7853dbd95d5b67886e73` | |
| `actions/setup-go` | `v7.1.0` | `d8cbb8045d7f43706b9177cceb36c1f91a6644d5` | |
| `game-ci/unity-test-runner` | `v4.4.0` | `32e57712352b500e17974b245a6dce9e11a73213` | `unityVersion` ignoré pour un projet complet : la version vient de `ProjectVersion.txt` |
| `game-ci/unity-builder` | `v4.8.2` | `4423ee75828dff56037d1d1cfdac6b68e3a6ba00` | |
| NUnit (tests purs de `Game.AR`, `tools/ar-pure-tests/`) | `3.14.0`, `NUnit3TestAdapter` `4.6.0` | — | |
| gitleaks `8.30.1`, archive `linux_x64` | — | sha256 `551f6fc83ea457d62a0d98237cbad105af8d557003051f41f3e7ca7b3f2470eb` | `linux_arm64` : `e4a487ee7ccd7d3a7f7ec08657610aa3606637dab924210b3aee62570fb4b080` |
| Runner `ubuntu-24.04` | Docker 28.0.4, Compose 2.38.2 | — | .NET 11.0.100 préinstallé : la CI installe le SDK 10.0.115 à part |
| Runner `macos-26` | Ruby 3.4.13, fastlane 2.242.0 préinstallé | — | Version de Xcode non relevée ; `release.yml` n'a jamais été exécuté |
| `com.unity.inputsystem` | `1.19.0` retenue dans `client/Packages/manifest.json` | — | 1.20.1 n'a été vue que sur un miroir ; à relever à la première ouverture |

Les SHA ont été relus par un relecteur indépendant contre les tags.
