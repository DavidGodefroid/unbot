# ADR 0010 — Budget réseau du match d'escouade : socket Protobuf, trames groupées, variations et sièges

- Statut : acceptée
- Date : 2026-12-03
- Décidée par : l'orchestrateur
- Issue : #21 (transport client), #20 (serveur de match)
- Modifie : `proto/match.proto` (ajouts seulement), ADR 0008 point 9 (complète et remplace deux règles : contenu de `ServerFrame` et période des envois complets de robots). Aucun écart avec la section 5 de la spec dans la décision retenue.

## Contexte

La section 5 fixe moins de 20 kbit/s par client en 4G, des messages d'état à 10 Hz, un match autoritaire à 15 Hz et des robots distants interpolés avec 150 ms de retard. L'ADR 0008 (point 9) a regroupé les états dans `ServerFrame` (17) et compacté les robots (`CompactRobotPose`, 18). L'agent du transport (#294 à #307, `NetworkBudgetTests`) mesure encore, sans serveur, avec ces formes : non-hôte envoyé 21,0 kbit/s (Protobuf seul 4,8), hôte envoyé 51,3 (17,5), non-hôte reçu 51,2 (26,0). L'enveloppe JSON du SDK domine, mais la charge Protobuf reçue (26,0) dépasse déjà seule le budget.

Ce qui a été lu aux sources, aux versions figées (`raw.githubusercontent.com`, tags `v3.42.0`, `v1.49.0`, `v3.23.0`) :

1. **Le serveur accepte Protobuf.** `server/socket_ws.go` (Nakama v3.42.0) lit le paramètre `format` : `""`/`json` → JSON, `protobuf` → Protobuf, autre → 400. `session_ws.go` décode et encode alors `rtapi.Envelope` par `proto.Unmarshal`/`proto.Marshal` et écrit des trames WebSocket binaires. Le jeton est lu dans l'en-tête `Authorization: Bearer …` ou, à défaut, dans le paramètre `token`. Le test d'intégration du serveur (`server/internal/itest/realtime.go`, branche `server/20-match-8`) s'en sert déjà (`/ws?format=protobuf&status=false`).
2. **Le SDK .NET/Unity figé ne sait écrire que du JSON.** `Nakama/Socket.cs` (nakama-dotnet v3.23.0, embarqué par nakama-unity v3.23.0) construit l'URL `/ws?lang=…&status=…&token=…` sans `format`, sérialise chaque enveloppe par `ToJson()` (TinyJson) et décode par `FromJson<WebSocketMessageEnvelope>()`. Les adaptateurs envoient en `WebSocketMessageType.Text`. Aucune option de sérialisation ; un `ISocketAdapter` personnalisé ne change pas le format, qui est fixé dans `Socket`.
3. **`ClientWebSocket` est déjà ce qu'utilise le SDK sur iOS et Android.** `Packages/Nakama/Runtime/ClientExtensions.cs` (nakama-unity v3.23.0) : `NewSocket` prend `WebSocketStdlibAdapter` (qui enveloppe `System.Net.WebSockets.ClientWebSocket`) sur toute plateforme sauf WebGL. Le CHANGELOG du SDK .NET (3.11.0) en a fait l'adaptateur par défaut, et la 3.21.0 corrige un problème IL2CPP (`Preserve` sur des types de flux) et une course à la fermeture sous Mono. L'adaptateur ne gère pas le ping lui-même (seulement `KeepAliveInterval` de 15 s) : il compte sur `ClientWebSocket` pour répondre aux pings de contrôle que le serveur envoie toutes les `socket.ping_period_ms` (sinon le serveur ferme après `pong_wait_ms`).
4. **Une diffusion à émetteur nul n'a pas de présence.** `runtime_go_match_core.go` (v3.42.0, `validateBroadcast`) ne remplit `MatchData.presence` que si `sender != nil`. `MatchData.match_id` vaut `fmt.Sprintf("%v.%v", id, node)` : un UUID de 36 caractères, un point et le nom du nœud (`--name`, 1 à 16 caractères, `nakama` par défaut, `unbot1` dans `server/docker-compose.yml`), soit 43 caractères chez nous. Le serveur JSON écrit avec `protojson` (`UseProtoNames`, `UseEnumNumbers`, sans valeurs vides). `MatchDataSend.match_id` est obligatoire dans l'autre sens.
5. **`reliable` n'a pas d'effet sur une WebSocket.** `sessionWS.SendBytes(payload, reliable)` met tout dans la même file ; si la file sortante d'une session est pleine, la session est fermée (`ErrSessionQueueFull`).
6. **Unité de `tick`.** Le serveur de match (`server/internal/squad`, branches `server/20-match-7` et `-8`) ne lit jamais `tick` : il recopie `RobotSnapshot` tel quel dans `HostMigration.last_snapshot` ; il tourne à `TickRate = 15`. Le client (`Interpolators.cs`, #307) suppose « pas de simulation de l'émetteur à 30 Hz » (`GameSimulation.StepsPerSecond = 30`) et s'en sert comme horloge de l'émetteur pour `RemoteClock`. Rien ne l'écrit dans le contrat.
7. **Sièges et hôte.** Le contrat attribue `seat` (ADR 0008) mais aucun message ne relie un siège à un identifiant de joueur ; aucun message n'annonce l'hôte à l'entrée ni après une reprise (`client/README.md` de #307 le relève, `MatchTransport.SeatOfUser` reste sans source).
8. **Une trame « à 10 Hz » dans une boucle à 15 Hz.** Le match ne peut émettre qu'à ses pas (66,7 ms). Dix trames par seconde tombent donc à 1 ou 2 pas d'intervalle (67 ou 133 ms), et quand deux `PlayerState` d'un même client arrivent entre deux trames, le premier est perdu pour les autres.

## Mesures

Banc jetable (non versionné) : vrai `heroiclabs/nakama:3.42.0` (digest de `docs/versions.md`) et PostgreSQL 16.16 en conteneurs, module Go jetable construit dans `heroiclabs/nakama-pluginbuilder:3.42.0` qui relaie selon les règles à comparer (match à 15 Hz, `BroadcastMessage(…, nil, …)`), quatre clients Go (gorilla/websocket, `rtapi` de nakama-common v1.49.0) en JSON (forme exacte du SDK pour l'envoi : `{"match_data_send":{"match_id":"…","op_code":"1","presences":[],"data":"…"}}`) ou en Protobuf. Messages encodés par le code Go généré de la proposition (`protoc-gen-go` v1.36.12). 60 s par mesure, 4 joueurs, 12 robots dont 6 bougent, octets de charge utile WebSocket (critère de l'ADR 0008), envois en phase décalée de 23 ms d'un client à l'autre.

Deux profils d'événements, faute d'en avoir un dans le critère :

- **léger** = test d'intégration du serveur (`squad_bandwidth_test.go`) : 1 tir de joueur/s et 1 tir de robot/s pour l'escouade, tirs de robot bloqués ;
- **soutenu** = hypothèses de `NetworkBudgetTests` : 4,5 `ShotClaim`/s par joueur (fusil d'assaut la moitié du temps), une touche sur deux, un kill pour dix touches, 4 tirs de robot/s dont la moitié non bloqués. Cela donne 9 `RobotDamaged`/s diffusés, contre environ 2,4/s dans `NetworkBudgetTests`, dont la boucle de touches sous-estime le taux.

Robots « pessimistes » (lignes A à J) : les 6 robots mobiles vont jusqu'à 3,6 m/s et leur visée change à chaque pas. Robots « annexe A » (lignes K à R) : 2,4 m/s au plus, pas de visée en mouvement, 2 robots immobiles en Visée (jetons d'attaque).

kbit/s de charge utile WebSocket (en-têtes WebSocket non comptés : +0,3 à 0,4 reçus, +0,5 à 1,1 envoyés) :

| | Variante | Léger : reçu non-hôte | envoyé hôte | envoyé non-hôte | Soutenu : reçu non-hôte | envoyé hôte | envoyé non-hôte |
|---|---|---|---|---|---|---|---|
| A | ADR 0008 tel quel, JSON du SDK, trames à 10 Hz (1 ou 2 pas) | 43,2 | 42,5 | 14,9 | 65,3 | 53,9 | 21,9 |
| B | A en Protobuf | 30,1 | 25,4 | 8,0 | 42,6 | 31,6 | 11,7 |
| C | B + pose compacte des joueurs | 24,9 | 23,7 | 6,2 | 37,3 | 29,9 | 9,9 |
| D | C + sièges dans les événements | 23,7 | 23,4 | 6,2 | 32,3 | 28,8 | 9,9 |
| E | D, trame à chaque pas qui a du nouveau (≤ 15/s), joueurs nouveaux seulement | 26,1 | 23,4 | 6,2 | 34,4 | 28,8 | 9,9 |
| F | E en JSON du SDK | 39,1 | 39,7 | 12,6 | 55,7 | 50,0 | 19,6 |
| G | E + événements dans `ServerFrame` + `ClientFrame` (pose et robots dans une enveloppe) | 25,9 | 19,7 | 6,4 | 27,5 | 25,1 | 10,1 |
| G2 | G, nœud nommé `u` (identifiant de match de 38 caractères) | 25,3 | 19,3 | 6,0 | 26,9 | 24,3 | 9,5 |
| H | G2 + tous les robots toutes les 5 s | 24,7 | 18,6 | 6,0 | 26,2 | 23,6 | 9,5 |
| J | H + variations de robots (`RobotDelta`) | 20,4 | 14,3 | 6,0 | 21,4 | 19,3 | 9,5 |
| K | J, robots selon l'annexe A | 20,3 | 14,2 | 6,0 | 21,3 | 19,2 | 9,5 |
| L | K avec trames à 10 Hz (1 ou 2 pas) | 16,9 | 14,1 | 6,0 | 19,9 | 19,2 | 9,4 |
| **P** | **K + variations de joueurs (`PlayerDelta`) : décision** | **17,7** | **14,2** | **6,0** | **19,2** | **19,2** | **9,5** |
| R | P avec le nœud `unbot1` (43 caractères) | — | — | — | 19,9 | 20,0 | 10,1 |
| I | H + robots mobiles à 5 Hz (écart) | 18,7 | 12,6 | 6,0 | 20,2 | 17,6 | 9,5 |
| M | K + robots mobiles à 5 Hz (écart) | 16,3 | 10,6 | 6,0 | 18,2 | 15,6 | 9,4 |

L'hôte reçoit toujours moins qu'un non-hôte (il ne reçoit pas les robots) : 9,8 et 10,7 kbit/s en P. Dans les lignes J, K, P et R, chaque client a reconstruit les 12 robots et les 3 coéquipiers à l'identique de leurs derniers envois (contrôle de fin de mesure) : les variations ne dérivent pas.

Tailles réelles (Go, `google.golang.org/protobuf` v1.36.12) :

| Élément | Octets |
|---|---|
| Enveloppe Protobuf reçue (`MatchData` sans présence), identifiant de 43 car. | charge + 49 (charge vide) à + 55 (charge ≥ 128 o, `reliable` vrai) ; `reliable` faux : − 2 |
| Même enveloppe avec une présence (émetteur non nul) | charge + 140 à + 143 |
| Enveloppe Protobuf envoyée (`MatchDataSend`, `reliable` faux) | charge + 49 à + 53 |
| Enveloppe JSON reçue | 69 + identifiant + chiffres du code + base64 (4/3 de la charge) ; `protojson` insère au hasard des espaces (3 observées sur 172 o) |
| Chaque caractère du nom de nœud | 1 o par message, dans les deux sens |
| `PlayerState` flottants (tick 5400, arme, couverture, siège) / compact | 48 / 27 (`Vec3` 15, `Quat` 20, `CompactVec3` 9) |
| `PlayerDelta` (1,2 m/s, 70 °/s) | 15 |
| `CompactRobotPose` mobile / immobile | 24 / 18 |
| `RobotDelta` 2,4 m/s / visée seule / état seul | 9 / 4 / 4 |
| `ServerFrame` 3 joueurs + 6 robots, flottants / compacts | 315 / 252 |
| `RobotFireIntent` identifiant / siège | 60 / 24 |
| `RobotDamaged` identifiant / siège | 42 / 6 |
| `KillConfirmed` (1 aide) identifiant / sièges | 80 / 9 |
| `ScoreUpdate` identifiant / siège | 48 / 12 |
| `ShotClaim` / `DamageReport` / `SquadRoster` (4 sièges) | 45 / 7 / 178 |

Décompte du reçu non-hôte en P, profil soutenu (19,2 kbit/s ≈ 2 400 o/s) : environ 15 enveloppes/s × 52 o ≈ 780 o/s (un tiers), 3 coéquipiers × 10/s × ~17 o ≈ 510 o/s, 8 robots changés × 10/s × ~11 o plus un complet toutes les 5 s ≈ 900 o/s, événements ≈ 210 o/s.

**Gigue (mesurée en local, sans réseau).** Pour chaque flux (coéquipier, robots), part des images de rendu à 60 Hz où l'échantillon suivant n'est pas encore arrivé, donc où il faut extrapoler, à retard d'interpolation donné, après filtre du minimum comme `RemoteClock` :

| Émission des trames | 150 ms | 200 ms | 250 ms | Écart p99 entre échantillons nouveaux |
|---|---|---|---|---|
| 10 par seconde dans une boucle à 15 Hz (ADR 0008) : A à D, L | 5,8 à 30,2 % | 0,8 à 9,3 % | 0 à 2,1 % | 201 à 250 ms |
| À chaque pas qui a du nouveau (≤ 15/s) : E à R | 0,4 à 15,3 % | 0 à 2,9 % | 0 à 1,0 % | 135 à 218 ms |

Ces chiffres varient beaucoup d'une mesure à l'autre parce que la machine (4 cœurs) faisait tourner jusqu'à deux bancs à la fois : ils comparent les deux règles, ils ne prédisent pas le comportement en 4G. La borne théorique explique l'ordre de grandeur : il faut attendre l'intervalle d'envoi (100 ms), plus l'attente du prochain pas du serveur (0 à 67 ms), plus la gigue du réseau. 150 ms ne laissent donc que 50 ms pour ces deux dernières.

## Décision

### 1. Socket temps réel en Protobuf, écrit par nous

Le client parle au socket temps réel en Protobuf (`/ws?format=protobuf&status=false`, jeton dans `Authorization: Bearer`) avec un petit client écrit dans `client/Assets/Game/Net/` sur `System.Net.WebSockets.ClientWebSocket`, derrière l'interface `IMatchSocket` qui existe déjà. Il code et décode lui-même les seuls messages de `rtapi.Envelope` (nakama-common v1.49.0) dont le match a besoin : `cid` (1), `error` (11), `match` (12), `match_data` (14), `match_data_send` (15), `match_join` (16), `match_leave` (17), `match_presence_event` (18), avec le `ProtoWriter`/lecteur déjà présents. Le SDK Nakama reste utilisé pour l'authentification, la session et les RPC ; c'est lui qui fournit le jeton. Les états partent avec `reliable` à faux. Ce n'est pas un nouveau service : la section 3 dit déjà « WebSocket, messages Protobuf ».

### 2. Sièges et hôte : `SquadRoster` (code 19)

Le serveur envoie `SquadRoster` à tous, de façon fiable, à chaque entrée dans le match (reprise comprise, d'abord à l'entrant), à chaque départ et à chaque migration d'hôte. Il porte tous les sièges (`seat`, `user_id`, `connected`) et `host_seat`. `HostMigration` reçoit `new_host_seat`. Un siège ne change pas jusqu'à la fin du match (ADR 0008).

### 3. Événements par siège

Un client à jour lit et écrit les sièges : `RobotFireIntent.target_seat`, `RobotDamaged.by_seat`, `KillConfirmed.by_seat` et `assist_seats`, `ScoreUpdate.seat`, `PickupGranted.seat`, `DownedState.seat` et `reviver_seat`. Le serveur remplit les deux formes tant que des clients de l'ancienne forme existent, puis seulement les sièges ; les champs d'identifiant restent au contrat (on ne retire rien).

### 4. Pose compacte des joueurs

`PlayerState` reçoit `position_cm` (`CompactVec3`), `yaw_cdeg` et `pitch_cdeg` (centièmes de degré, `sint32`). Un client à jour les remplit et laisse `position` et `rotation` vides ; le roulis n'est pas transmis. Le serveur lit la position de l'une ou l'autre forme pour ses contrôles (relève, vraisemblance, couverture).

### 5. Une enveloppe par pas et par destinataire : `ServerFrame` et `ClientFrame`

- **Serveur → client.** À chaque pas du match (15 Hz), le serveur envoie à chaque client au plus un `ServerFrame`, et seulement s'il a du nouveau pour lui. La trame contient les `PlayerState` reçus depuis la trame précédente (et non plus le dernier de chaque membre), les robots changés selon le point 6, et les événements du même pas destinés à ce client : `fire_intents` (au lieu du message 3), `robots_damaged` (6), `kills` (7), `scores` (8), `downed` (13). Le client garde la dernière pose connue de chaque siège. Comme le serveur n'émet de toute façon qu'à ses pas, les événements ne sont pas retardés. Les autres messages (9, 12, 14, 16, 19) restent séparés.
- **Client → serveur.** Chaque client envoie à 10 Hz un `ClientFrame` (code 20) qui porte sa pose et, pour l'hôte, ses robots selon la règle de 18. Il équivaut à un message 1 suivi d'un message 18, qui restent valides en entrée. Les événements du client (4, 5, 10, 11, 15) partent tout de suite, comme avant.

### 6. Variations

- **Robots.** `CompactRobotSnapshot.deltas` (`RobotDelta`) porte un robot changé en variation depuis la dernière pose de ce robot envoyée au même destinataire sur la même connexion : `dx_cm`, `dy_cm`, `dz_cm`, `dyaw_cdeg`, et `state`, `target_seat`, `aim_progress` seulement s'ils changent (champs `optional` : absent = inchangé). L'hôte en envoie au serveur, le serveur en recalcule pour chaque destinataire. Une trame `full` ne contient que des poses absolues. Les variations se calculent sur les valeurs entières déjà arrondies : elles ne dérivent pas.
- **Coéquipiers.** `ServerFrame.player_deltas` (`PlayerDelta`) porte de même la pose d'un coéquipier en variation depuis la dernière pose de ce siège envoyée à ce client (`dtick`, positions, lacet, tangage ; `weapon`, `status`, `in_cover` seulement s'ils changent). Le serveur la calcule ; les clients envoient toujours des poses absolues.
- **Envois complets.** Tous les robots partent toutes les 5 s (au lieu de chaque seconde, ADR 0008), plus après une entrée, une reprise et une migration d'hôte. Le transport est TCP : rien ne se perd sans que la connexion se perde, et une reconnexion repart d'un envoi complet et d'une pose absolue par siège.

### 7. Unité de `tick`

- `PlayerState.tick`, `RobotSnapshot.tick` et `CompactRobotSnapshot.tick` comptent les pas de simulation de l'émetteur, 30 par seconde (`GameSimulation.StepsPerSecond`). Ils ne reculent jamais pendant une connexion au socket. Le serveur ne les interprète pas et les recopie tels quels. Le récepteur s'en sert comme horloge de l'émetteur.
- `ServerFrame.tick` est le numéro de pas du match autoritaire, 15 par seconde.
- C'est écrit en commentaire dans `proto/match.proto` ; aucun champ n'est nécessaire.

### 8. Retard d'interpolation

Le retard reste 150 ms (section 5). Quand l'échantillon suivant manque, le client extrapole au plus 100 ms depuis la dernière vitesse connue, puis fige. Le test sur appareil en 4G mesure la part d'images extrapolées, comme le fait le banc. Si elle dépasse 5 %, une ADR proposera 200 ms ; ce serait un écart à la section 5, soumis à l'humain. Aucun champ n'est nécessaire : `tick` suffit pour mesurer la gigue.

### 9. Nom du nœud

Le nom de nœud Nakama de production fait au plus 2 caractères (par exemple `u1`). Chaque caractère coûte 1 octet par message dans les deux sens : 0,6 à 0,8 kbit/s mesurés entre `unbot1` et `u`. Le changement se fait dans `server/docker-compose.yml` et la configuration de déploiement (`devops`).

### 10. Critère

Le critère de l'ADR 0008 (60 s, 4 joueurs, 12 robots dont 6 bougent, charge utile WebSocket, maximum sous 20 kbit/s) se joue contre Nakama avec deux profils d'événements, le léger et le soutenu décrits plus haut. Les deux doivent passer. Le test publie aussi la part d'images à extrapoler à 150 ms.

## Options écartées

| Option | Effet mesuré ou estimé | Pourquoi écartée |
|---|---|---|
| Garder le SDK et son JSON | A, F : 39 à 65 kbit/s | Le SDK 3.23.0 n'a pas d'option Protobuf (confirmé) |
| Protobuf seul, formes de l'ADR 0008 | B : 30,1 / 42,6 reçus | Insuffisant : la charge seule dépasse 20 |
| Trames à 10 Hz d'une boucle à 15 Hz (ADR 0008 à la lettre) | L : −1,4 à −3,4 kbit/s par rapport à K, mais 5,8 à 30,2 % d'images extrapolées à 150 ms | Gigue structurelle de 67 ms et échantillons perdus |
| Robots mobiles à 5 Hz | M : 16,3 / 18,2 reçus, hôte 10,6 / 15,6 | **Écart à la section 5** (RobotSnapshot à 10 Hz), et plus d'extrapolation (12 à 19 % à 150 ms). À garder en réserve, décision humaine |
| « 5 Hz pour les robots immobiles » | ≈ 0 | Un robot immobile n'est déjà envoyé que dans l'envoi complet |
| Envois complets toutes les 5 s au lieu d'1 s | H − G2 : −0,6 à −0,7 kbit/s | Retenue (point 6) |
| Quantification plus grossière (décimètres, degrés) | Positions absolues : 0 (un varint de 2 octets couvre ±81 m en cm comme en dm) ; lacet en dixièmes de degré : −1 o par pose, ≈ −0,5 kbit/s (estimé) | Gain faible ; avec les variations, le centimètre tient déjà sur 1 octet |
| `ShotClaim` compact (origine en cm, direction en lacet et tangage) | 45 → ~27 o, −0,6 kbit/s envoyés en profil soutenu (estimé) | Pas nécessaire aujourd'hui ; première réserve si l'envoi de l'hôte (19,2) dépasse en CI |
| Événements du client dans `ClientFrame` | −2 à −3 kbit/s envoyés par l'hôte en profil soutenu (estimé) | Retarde `RobotFireIntent` et `ShotClaim` jusqu'à 100 ms : écart à « à l'événement » (section 5) |
| Poussée par `nk.StreamSend` (enveloppe ~10 o) | `StreamData.data` est un `string` : la charge binaire devrait passer en base64 (+33 %) | Plus cher que l'enveloppe de match dès ~150 o de charge |
| Retard d'interpolation de 200 ms | 0 à 2,9 % d'images extrapolées en local au lieu de 0,4 à 15,3 % | **Écart à la section 5** ; attendre la mesure sur appareil (point 8) |
| Match autoritaire à 30 Hz | Attente au serveur de 0 à 33 ms, mais jusqu'à 30 trames/s avec enveloppe | **Écart à la section 5** (15 Hz) et budget dépassé |

## Conséquences

- `proto/match.proto` gagne les codes 19 et 20, les messages `SquadRoster`, `SeatAssignment`, `ClientFrame`, `RobotDelta` et `PlayerDelta`, ainsi que des champs dans `PlayerState`, `RobotFireIntent`, `RobotDamaged`, `KillConfirmed`, `ScoreUpdate`, `PickupGranted`, `DownedState`, `HostMigration`, `CompactRobotSnapshot` et `ServerFrame` (diff ci-dessous). Rien n'est retiré ni renommé. Vérifié sur une copie jetable : `buf lint` passe, et `buf breaking` passe contre `origin/main` (`.git#ref=origin/main,subdir=proto`) comme contre une copie de `main` ; `buf format` ne change rien ; le Go généré par `protoc-gen-go` v1.36.12 compile (`go vet` dans l'image `nakama-pluginbuilder:3.42.0`).
- `optional` (presence proto3) s'utilise dans un fichier `proto3` avec buf 1.75.0 et `protoc` 36.2. Le codec C# écrit à la main de `Game.Net` le traite comme « champ présent sur le fil ».
- **Serveur (#20).** Le serveur décode `PlayerState` (les deux formes de position), garde par destinataire la dernière pose envoyée de chaque robot et de chaque siège, regroupe ses envois par pas et par destinataire, envoie `SquadRoster` et applique `ClientFrame`. Coût CPU : 4 encodages de trame par pas au lieu d'un, négligeable à cette taille.
- **Transport client (#21).** Nouveau `IMatchSocket` Protobuf sur `ClientWebSocket` ; `NakamaMatchSocket` (JSON) reste comme repli. `SeatOfUser` et l'annonce de l'hôte viennent de `SquadRoster`. Le client reconstitue les robots et coéquipiers à partir des variations, et remet ses bases à zéro à chaque connexion. `NetworkBudgetTests` prend les enveloppes Protobuf réelles (+49 à +55 o en réception, +49 à +53 en envoi), un identifiant de 38 + longueur du nom de nœud, et des identifiants de joueur de 36 caractères (il utilisait « b », « c », « d »).
- **Coût du client de socket : ESTIMÉ.** Environ 300 à 400 lignes plus leurs tests EditMode : URL et en-tête, boucle de lecture avec réassemblage des trames fragmentées, file d'envoi à un seul écrivain (`ClientWebSocket` n'accepte qu'un `SendAsync` à la fois), corrélation par `cid` pour `match_join`/`match`/`error`, présences, fermeture. La machine de reprise de `MatchTransport` ne change pas.
- **IL2CPP : NON CONFIRMÉ.** Il est seulement confirmé que le SDK officiel utilise ce même `ClientWebSocket` sur iOS et Android (point 3 du contexte). Restent à observer dans un build IL2CPP iOS et Android (Unity 6000.3.29f1, CI) puis sur appareil : la connexion `wss`, l'en-tête `Authorization`, la réponse automatique aux pings du serveur, la fermeture propre, le besoin d'un `link.xml`. La documentation Unity n'était pas joignable.
- Le budget du profil soutenu est tenu de justesse : 19,2 kbit/s reçus et 19,2 envoyés par l'hôte avec un nœud `u`, 19,9 et 20,0 avec `unbot1`. Le nom court (point 9) est nécessaire ; la première réserve est `ShotClaim` compact.
- L'ADR 0008, point 9, est complétée : le contenu de `ServerFrame` (joueurs nouveaux seulement), la cadence (à chaque pas qui a du nouveau) et la période des envois complets (5 s) changent.

## Modifications exactes de `proto/match.proto`

Diff contre `main` (`f05f88a`), ajouts seulement (0 ligne retirée) :

```diff
@@ enum OpCode
   OP_CODE_COMPACT_ROBOT_SNAPSHOT = 18;
+  // ADR 0010
+  OP_CODE_SQUAD_ROSTER = 19;
+  OP_CODE_CLIENT_FRAME = 20;
 }
 
 // 1  client -> serveur -> tous, 10 Hz
+// ADR 0010 : tick compte les pas de simulation de l'emetteur (30 par seconde), ne
+// recule jamais pendant une connexion au socket ; le serveur ne l'interprete pas.
 message PlayerState {
@@
   uint32 seat = 7;
+  // ADR 0010 : pose compacte. Un client a jour remplit ces trois champs et laisse
+  // position et rotation vides. Position en centimetres, lacet (autour de Y) et
+  // tangage en centiemes de degre ; le roulis n'est pas transmis.
+  CompactVec3 position_cm = 8;
+  sint32 yaw_cdeg = 9;
+  sint32 pitch_cdeg = 10;
 }
@@ message RobotFireIntent
   uint32 shot_seq = 4;
+  // ADR 0010 : siege de la cible, a la place de target_user_id.
+  uint32 target_seat = 5;
 }
@@ message RobotDamaged
   string by_user_id = 3;
+  // ADR 0010 : siege du tireur, a la place de by_user_id.
+  uint32 by_seat = 4;
 }
@@ message KillConfirmed
   repeated string assist_user_ids = 4;
+  // ADR 0010 : sieges, a la place de by_user_id et assist_user_ids.
+  uint32 by_seat = 5;
+  repeated uint32 assist_seats = 6;
 }
@@ message ScoreUpdate
   int32 health = 4;
+  // ADR 0010 : siege du joueur, a la place de user_id.
+  uint32 seat = 5;
 }
@@ message PickupGranted
   string user_id = 2;
+  // ADR 0010 : siege du joueur, a la place de user_id.
+  uint32 seat = 3;
 }
@@ message DownedState
   float revive_progress = 4;
+  // ADR 0010 : sieges, a la place de user_id et reviver_user_id.
+  uint32 seat = 5;
+  uint32 reviver_seat = 6;
 }
@@ message HostMigration
   RobotSnapshot last_snapshot = 2;
+  // ADR 0010 : siege du nouvel hote.
+  uint32 new_host_seat = 3;
 }
@@
 // 18 hote -> serveur, 10 Hz : robots changes depuis le pas precedent,
 // tous les robots une fois par seconde (full = true).
+// ADR 0010 : tick compte les pas de simulation de l'hote (30 par seconde) ; tous
+// les robots toutes les 5 s au lieu de chaque seconde, plus apres une entree, une
+// reprise et une migration d'hote.
 message CompactRobotSnapshot {
   uint32 tick = 1;
   repeated CompactRobotPose robots = 2;
   bool full = 3;
+  // ADR 0010 : robots changes, en variation depuis la derniere pose de ce robot
+  // envoyee au meme destinataire sur la meme connexion. Jamais dans une trame full.
+  repeated RobotDelta deltas = 4;
+}
+
+// ADR 0010. Variation d'un robot : position en centimetres et lacet en centiemes
+// de degre, ajoutes a la pose precedente ; un champ optionnel absent est inchange.
+message RobotDelta {
+  uint32 robot_id = 1;
+  sint32 dx_cm = 2;
+  sint32 dy_cm = 3;
+  sint32 dz_cm = 4;
+  sint32 dyaw_cdeg = 5;
+  optional RobotState state = 6;
+  optional uint32 target_seat = 7;
+  optional uint32 aim_progress = 8;
 }
 
 // 17 serveur -> chaque client, 10 Hz : dernier PlayerState de chaque autre
 // membre (seat rempli) et robots compacts, selon la meme regle que 18.
+// ADR 0010 : tick est le numero de pas du match autoritaire (15 par seconde).
+// Une trame n'est envoyee que si elle porte du nouveau pour son destinataire :
+// seuls les PlayerState recus depuis la trame precedente y figurent.
 message ServerFrame {
   uint32 tick = 1;
   repeated PlayerState players = 2;
   CompactRobotSnapshot robots = 3;
+  // ADR 0010 : evenements du meme pas destines a ce client, dans l'ordre ou le
+  // serveur les a produits, au lieu de messages 3, 6, 7, 8 et 13 separes.
+  repeated RobotFireIntent fire_intents = 4;
+  repeated RobotDamaged robots_damaged = 5;
+  repeated KillConfirmed kills = 6;
+  repeated ScoreUpdate scores = 7;
+  repeated DownedState downed = 8;
+  // ADR 0010 : poses de coequipiers en variation depuis la derniere pose de ce
+  // siege envoyee a ce client sur la meme connexion (sinon dans players).
+  repeated PlayerDelta player_deltas = 9;
+}
+
+// ADR 0010. Siege d'un membre de l'escouade (1 a 4, stable jusqu'a la fin du match).
+message SeatAssignment {
+  uint32 seat = 1;
+  string user_id = 2;
+  bool connected = 3;
+}
+
+// 19 serveur -> tous, fiable : tous les sieges et l'hote courant. Envoye a chaque
+// entree dans le match (reprise comprise), depart et migration d'hote.
+message SquadRoster {
+  repeated SeatAssignment seats = 1;
+  uint32 host_seat = 2;
+}
+
+// 20 client -> serveur, 10 Hz (ADR 0010) : la pose du joueur et, pour l'hote, ses
+// robots selon la regle de 18, dans une seule enveloppe. Equivaut a un message 1
+// suivi d'un message 18.
+message ClientFrame {
+  PlayerState state = 1;
+  CompactRobotSnapshot robots = 2;
+}
+
+// ADR 0010. Variation de la pose compacte d'un coequipier ; un champ optionnel
+// absent est inchange.
+message PlayerDelta {
+  uint32 seat = 1;
+  uint32 dtick = 2;
+  sint32 dx_cm = 3;
+  sint32 dy_cm = 4;
+  sint32 dz_cm = 5;
+  sint32 dyaw_cdeg = 6;
+  sint32 dpitch_cdeg = 7;
+  optional WeaponId weapon = 8;
+  optional PlayerStatus status = 9;
+  optional bool in_cover = 10;
 }
```

Les deux commentaires d'en-tête de l'ADR 0008 (« 10 Hz : dernier PlayerState de chaque autre membre », « tous les robots une fois par seconde ») restent, puisqu'on n'ajoute que des lignes. Les lignes « ADR 0010 » qui les suivent les remplacent ; l'orchestrateur peut préférer réécrire ces deux commentaires dans la même PR.

## Ce qui est confirmé, mesuré ou estimé

**Confirmé aux sources (versions figées)**

- Nakama 3.42.0 accepte `format=protobuf` sur `/ws` et répond en trames binaires Protobuf ; jeton par en-tête `Bearer` ou paramètre `token` (`socket_ws.go`, `session_ws.go`).
- Avec un émetteur nul, `MatchData.presence` est omise ; `match_id` = UUID + « . » + nom du nœud (`runtime_go_match_core.go`) ; nom de nœud de 1 à 16 caractères, `nakama` par défaut (`config.go`) ; `unbot1` dans `server/docker-compose.yml`.
- `reliable` n'a pas d'effet sur la file d'une session WebSocket ; une file pleine ferme la session (`session_ws.go`).
- Le SDK nakama-dotnet 3.23.0 (embarqué par nakama-unity 3.23.0) n'écrit et ne lit que du JSON, sans option (`Socket.cs`) ; nakama-unity 3.23.0 utilise `WebSocketStdlibAdapter`, donc `ClientWebSocket`, sur iOS et Android (`ClientExtensions.cs`).
- Le serveur de match (`server/20-match-7` et `-8`) tourne à 15 Hz et ne lit pas `tick` ; le client (#307) suppose 30 Hz.
- `rtapi.Envelope` de nakama-common v1.49.0 : numéros de champ de `MatchData` (1 `match_id`, 2 `presence`, 3 `op_code`, 4 `data`, 5 `reliable`) et de `MatchDataSend` (1, 2, 3, 4 `presences`, 5).

**Mesuré (contre un vrai Nakama 3.42.0, banc jetable)**

- Tous les débits du tableau, les tailles d'enveloppe en JSON et en Protobuf, l'omission de la présence sur le fil, la longueur de l'identifiant (43 car. avec `unbot1`, 38 avec `u`).
- Les tailles d'encodage de chaque message (Go, protobuf v1.36.12).
- La reconstruction exacte des robots et coéquipiers à partir des variations, sur 60 s.
- La gigue due à la règle d'émission des trames, en local seulement.

**Estimé ou non confirmé**

- Le coût du client de socket (300 à 400 lignes).
- Le fonctionnement de `ClientWebSocket` sous IL2CPP avec Unity 6000.3 (connexion, en-tête, pings, fermeture, stripping) : non observé, seulement déduit de l'usage qu'en fait le SDK officiel.
- Le comportement en 4G : gigue, part d'images extrapolées, surcoût TCP, TLS et radio.
- Les gains de `ShotClaim` compact, du lacet en dixièmes de degré et des événements du client dans `ClientFrame`.
- Les profils d'événements eux-mêmes, qui sont des hypothèses : le critère de l'ADR 0008 n'en fixe pas.
- Le code C# (codec, client de socket) : rien n'a été compilé ni testé côté Unity dans cette étude.

## Questions ouvertes

1. Les deux profils d'événements doivent-ils entrer dans le critère ? Le profil soutenu passe de justesse (19,2 kbit/s) et pourrait être instable en CI.
2. Si la mesure 4G dépasse 5 % d'images extrapolées à 150 ms : faut-il passer à 200 ms ? C'est un écart à la section 5, qui demande une décision humaine.
3. Si le budget n'est pas tenu sur appareil, faut-il des robots mobiles à 5 Hz ? Écart à la section 5, décision humaine.
4. Faut-il renommer le nœud en production (`u1`) ? C'est le périmètre de `devops`.

## Validation

À valider par l'orchestrateur. Décision du mainteneur requise : non pour la décision retenue (aucun écart avec la section 5, aucun service tiers) ; oui pour les options marquées « écart ».

## Validation par l'orchestrateur

- **Critère.** Les deux profils d'événements, léger et soutenu, font partie du critère (point 10). Si le profil soutenu fluctue en CI, la première réserve est le `ShotClaim` compact, à décider par une ADR ; aucune fréquence ne baisse sans décision humaine.
- **Nom du nœud.** Retenu : `u1`, dans `server/docker-compose.yml` et la configuration de déploiement.
- **Retard d'interpolation.** 150 ms. Le passage à 200 ms, écart à la section 5, est une décision humaine, à prendre seulement si le test sur appareil mesure plus de 5 % d'images extrapolées. Il est ajouté aux demandes en attente de `docs/status.md`.
- **Contrat C#.** `core/Runtime/Contracts/Match.cs` reçoit dans la même PR les codes 19 et 20 et les types correspondants (ajouts seulement).
- **Client de socket.** Le client Protobuf sur `ClientWebSocket` n'ajoute aucun service ni dépendance ; son fonctionnement sous IL2CPP reste à observer en CI puis sur appareil.

## Amendement du 2026-12-03 : sièges seuls dans les événements

Aucun client de l'ancienne forme n'a été publié. Le serveur ne remplit donc plus que les sièges dans les événements (`target_seat`, `by_seat`, `assist_seats`, `seat`, `reviver_seat`, `new_host_seat`) et laisse vides les champs d'identifiant correspondants, qui restent au contrat. Le client retrouve l'identifiant d'un siège par `SquadRoster`. Mesure du serveur (#412) en profil soutenu, reçu par un non-hôte : 22,3 à 23,6 kbit/s avec les deux formes, 18,1 avec les sièges seuls.

Le profil soutenu se mesure sur la durée où des robots restent en vie, au moins 15 s : avec les points de vie de `balance/robots.json`, l'escouade les détruit en 16 à 27 s.

## Amendement du 2026-12-03 : durée de mesure du profil soutenu

Le profil soutenu se mesure sur la durée où des robots restent en vie, groupe après groupe, de la pose des robots au dernier détruit, entractes exclus : au moins 20 s, au plus 60 s. À 9 touches par seconde et un kill pour dix touches, l'escouade détruit un groupe de 12 robots en 12 à 21 s selon la composition tirée ; le test enchaîne donc les groupes, chacun joué comme le premier, jusqu'à 20 s de mesure (#546). Le débit est la somme des octets des fenêtres rapportée à la somme de leurs durées.

