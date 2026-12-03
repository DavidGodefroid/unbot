# ADR 0008 — Compléments au contrat du match d'escouade

- Statut : acceptée
- Date : 2026-12-03
- Décidée par : l'orchestrateur
- Modifie : `proto/match.proto` (ajouts seulement), `docs/rpc.md` (erreurs de match, jeton d'escouade)

## Contexte

Le serveur de match (issue #20, PR #258 à #264) a dû choisir là où l'annexe D se tait. Une relecture indépendante a joué le serveur contre Nakama 3.42.0 et PostgreSQL 16 réels, et a trouvé en plus :

- un groupe ne se termine jamais quand l'hôte ne place pas tous ses robots, alors que l'annexe A demande d'en placer moins plutôt que mal ;
- un client qui redémarre pendant les 30 s de place gardée voit tous ses tirs refusés, faute de règle sur la portée de `shot_seq` ;
- quand le créateur de l'escouade est parti, plus personne n'obtient de jeton ;
- le budget de la section 5 (moins de 20 kbit/s par client) est dépassé : 40 à 92 kbit/s reçus par un non-hôte, 25 à 77 kbit/s envoyés par l'hôte, charge utile seule. Une enveloppe Nakama coûte environ 56 octets, et chaque `PlayerState` et chaque `RobotSnapshot` est relayé dans sa propre enveloppe.

## Décision

### 1. Codes de `MatchError`

`MatchError.code` prend une des valeurs du tableau de `docs/rpc.md`, section « Erreurs de match ». Un code s'ajoute par ADR ; on n'en retire pas. Le serveur n'envoie `MatchError` qu'à l'émetteur du message refusé, et le message refusé n'a aucun effet.

### 2. Couverture déclarée

`PlayerState` reçoit `bool in_cover = 6`. Le client le remplit selon la règle de couverture de la section 4 ; le serveur ne régénère la vie que si le dernier `PlayerState` reçu le porte, comme en solo. Le serveur ne peut pas vérifier ce drapeau : c'est une limite assumée, du même ordre que `DamageReport.blocked`.

### 3. Changement d'arme et rechargement

Pas de nouveau message. Le serveur déduit le changement d'arme de `ShotClaim.weapon` et de `PlayerState.weapon`, et refuse par `FIRE_RATE` un tir d'une arme différente de la précédente moins de `switch_time_s` (de `balance/weapons.json`) après le dernier tir. Le rechargement reste déduit des pauses de tir.

### 4. Phases

- `LOBBY` → `SCANNING` quand deux joueurs sont connectés (`min_players` de l'escouade).
- `SCANNING` → `ENCOUNTER` à la réception du premier `PlacementReport` de l'hôte.
- Si l'hôte n'envoie aucun `PlacementReport` dans les 20 s qui suivent l'entrée en `SCANNING`, le serveur migre l'hôte vers le membre connecté suivant, comme pour une perte d'hôte.
- **Robot non placé.** Un robot de la composition que l'hôte n'a pas placé 10 s après l'entrée en `ENCOUNTER` est retiré du groupe : il ne compte ni comme détruit ni comme restant, et ne rapporte rien. Le groupe se termine quand tous les robots placés sont détruits. Le `WaveState` suivant ne le liste plus.
- Un nouvel objet est annoncé par un `WaveState` complet.

Ces deux délais sont des tolérances réseau, pas des valeurs d'équilibrage : ce sont des constantes nommées du serveur, documentées ici.

### 5. Composition

La composition d'un groupe se tire au niveau le plus haut parmi les joueurs connectés et à la plus courte série parmi eux, avec la menace de la cellule de l'hôte. Chaque joueur est crédité selon son propre état, comme le fait le serveur aujourd'hui.

### 6. Numéros de tir

`shot_seq` est strictement croissant par joueur et par connexion au socket. Le serveur remet à zéro le dernier numéro vu d'un joueur à chaque nouvelle connexion de ce joueur, y compris une reconnexion dans les 30 s.

### 7. Mort et déconnexion

Un joueur à terre qui se déconnecte reste à terre : sa mise à terre se résout selon la section 2 (relève ou mort au bout du délai), même si sa place est libérée entre-temps. S'il meurt, sa série se termine et le règlement l'enregistre, comme pour un joueur connecté.

### 8. Jeton d'escouade

Tout membre d'un match ouvert, l'hôte courant compris, obtient par `rpc_create_squad` un nouveau jeton de ce même match au lieu d'un nouveau match.

### 9. Budget réseau

Le serveur ne relaie plus `PlayerState` (1) ni `RobotSnapshot` (2) un par un. À chaque pas de 10 Hz, il envoie à chaque client un seul `ServerFrame` (code 17) qui contient :

- le dernier `PlayerState` reçu de chaque AUTRE membre, avec le champ ajouté `seat` (1 à 4, attribué par le serveur à l'entrée dans le match, stable jusqu'à la fin) ;
- les robots qui ont changé depuis la trame précédente, sous forme compacte (`CompactRobotPose`), plus tous les robots une fois par seconde, après une entrée dans le match, une reconnexion et une migration d'hôte. Le transport est une WebSocket sur TCP : aucune trame n'est perdue sans que la connexion le soit.

Formes compactes, ajoutées au contrat :

- positions en centimètres entiers signés (`sint32`), lacet en centièmes de degré (`sint32`), progression de visée de 0 à 255 (`uint32`) ;
- cible désignée par son siège (`target_seat`) au lieu de l'identifiant de joueur.

L'hôte envoie aussi ses robots sous forme compacte, par `CompactRobotSnapshot` (code 18), à 10 Hz, avec la même règle « changés, plus tous chaque seconde ». Les messages 1 et 2 restent valides en entrée, pour la compatibilité ; un client à jour ne les utilise plus pour les robots.

**Critère.** Un test d'intégration contre Nakama mesure, sur 60 s de combat à 4 joueurs et 12 robots dont la moitié se déplacent, les octets de charge utile WebSocket reçus et envoyés par chaque client. Le maximum doit rester sous 20 kbit/s. Les surcoûts TCP, TLS et de la radio 4G ne sont pas comptés ; ils seront mesurés au test sur appareil.

### 10. Rafales

Le serveur ne relaie au plus qu'un message de chaque type par émetteur et par pas pour les messages d'état (1, 2, 18). Les messages d'événement restent relayés un par un, sous une limite par émetteur assez basse pour qu'aucun client ne remplisse la file sortante d'un coéquipier. Un test d'intégration envoie 400 messages d'un client et vérifie qu'aucun autre socket n'est fermé.

### 11. Vraisemblance

Le serveur plafonne la vitesse déclarée par `PlayerState` (constante nommée, avec une tolérance pour la dérive du suivi AR et la gigue réseau) : un déplacement au-delà est ignoré pour les contrôles de distance, et la position retenue reste la dernière plausible. Il vérifie que la direction d'un `ShotClaim` pointe vers le robot visé, à une tolérance angulaire près. Il applique aux `RobotFireIntent` de l'hôte la cadence et le temps de visée de `balance/robots.json`.

## Conséquences

- `proto/match.proto` gagne `PlayerState.in_cover` et `PlayerState.seat`, `RobotPose.target_seat`, les messages `CompactVec3`, `CompactRobotPose`, `CompactRobotSnapshot`, `ServerFrame` et les codes 17 et 18. Rien n'est retiré ni renommé : `buf breaking` doit passer.
- Le serveur de match et le transport client (issue #21) suivent ces règles. Le client ne lit les robots et les coéquipiers que dans `ServerFrame`.
- Le budget réseau devient un critère testé. S'il n'est pas tenu avec ces formes, une nouvelle ADR décidera de baisser une fréquence, ce qui serait un écart à la section 5.

## Amendement du 2026-12-03 : élection de l'hôte hors pause et hôte muet en combat (#20, PR #559)

Ce point complète le point 4 et la règle de perte d'hôte de la spec (section 5).

- **Élection.** À chaque migration d'hôte (perte de l'hôte, hôte muet en `SCANNING` ou en `ENCOUNTER`), le serveur désigne le membre connecté le plus ancien dont le dernier `PlayerState` reçu, seul ou dans un `ClientFrame`, n'est pas `PAUSED`. Un joueur en pause, ou pas encore aligné sur le repère d'escouade (il envoie `PAUSED`), ne simule pas les robots. Un membre qui n'a encore envoyé aucun `PlayerState` compte comme hors pause ; une reconnexion garde le dernier état reçu. S'il n'y a aucun candidat hors pause, la règle d'avant s'applique : le membre connecté le plus ancien. Quand l'hôte est muet, la recherche part de la place qui suit l'hôte, dans l'ordre des places et en boucle.
- **Hôte muet en combat.** En `ENCOUNTER`, si le serveur ne reçoit de l'hôte aucun robot pendant 20 s, il passe l'hôte au membre suivant selon la règle ci-dessus. Seules comptent les poses ou variations de robots d'un `RobotSnapshot`, d'un `CompactRobotSnapshot` ou du champ `robots` d'un `ClientFrame`. Le délai part de l'entrée en `ENCOUNTER` puis de chaque désignation d'hôte. Le changement est annoncé comme une perte d'hôte : `HostMigration` avec le dernier instantané des robots, puis `SquadRoster`. Un hôte seul connecté reste hôte et son délai repart de zéro.
- Ce délai de 20 s est une tolérance réseau, constante nommée du serveur, et non une valeur d'équilibrage.

## Amendement du 2026-12-03 : tirs des robots sur l'hôte (#23, PR #571)

Ce point complète les points 1 et 11. Le banc d'escouade sur le code du produit (PR #568) a montré que l'hôte s'appliquait les tirs de ses propres robots avant leur acceptation : un tir refusé (`FIRE_RATE`) donnait un `DamageReport` inconnu du serveur (`UNKNOWN_SHOT`).

- **Côté client.** L'hôte traite les tirs de ses robots comme un coéquipier : il ne calcule l'esquive et n'envoie de `DamageReport` que pour un `RobotFireIntent` relayé par le serveur.
- **Côté serveur.** Un `RobotFireIntent` accepté est relayé à tous les joueurs connectés autres que l'hôte, et aussi à l'hôte quand il en est la cible. Un tir refusé n'est relayé à personne ; seul l'hôte reçoit le `MatchError`.
- Rien ne change dans `proto/match.proto` ni dans `docs/rpc.md`.
