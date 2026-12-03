# RPC Unbot

Contrat tenu par l'orchestrateur (`docs/spec.md`, section 6 et annexe D). On peut ajouter des champs, pas en retirer ni en renommer sans ADR.

## Règles communes

- Les RPC sont des RPC Nakama, appelés avec la session du joueur. Entrée et sortie en JSON, encodage UTF-8, noms de champs en `snake_case`.
- Chaque réponse réussie porte `"api_version": "MAJEUR.MINEUR"`. Version courante : `1.0`. Le client refuse de jouer en ligne si le majeur diffère du sien et propose la mise à jour.
- Le client peut envoyer `"api_version"` dans toute entrée. S'il l'envoie et que le majeur diffère, le serveur répond `VERSION_MISMATCH`.
- Les énumérations sont des chaînes, avec les noms de `proto/match.proto` : `PISTOL`, `ASSAULT_RIFLE`, `SNIPER_RIFLE` ; `SCOUT`, `SOLDIER`, `BRUTE`, `MARKSMAN` ; `MEDKIT`, `AMMO_CRATE`, `WEAPON_CRATE`.
- Les dates sont au format RFC 3339 en UTC. Les durées sont en millisecondes.
- Une cellule est un index H3 de résolution 9, en hexadécimal minuscule sur 15 caractères. Le client n'envoie jamais de coordonnées.
- Un champ inconnu dans une entrée est ignoré. Un champ inconnu dans une sortie est ignoré par le client.

## Erreurs

Une erreur est renvoyée dans le corps `{ "error": { "code": "...", "message": "..." } }`. `message` est destiné aux journaux, pas à l'affichage.

Précisions (ajoutées après le premier module serveur, sans changer les champs) :

- Une erreur du contrat arrive dans une réponse HTTP 200 dont le corps est l'objet `error` ci-dessus : le client lit le corps, pas le statut.
- Sans session du tout, Nakama répond lui-même 401 avant d'appeler le module : le client traite ce 401 comme `UNAUTHENTICATED`. Le module émet ce code pour un appel sans joueur (par clé HTTP) et pour un compte supprimé dont la session est encore acceptée par Nakama : un tel appel n'écrit jamais rien.
- Une panne interne (base injoignable, par exemple) n'a pas de code dans ce contrat : le module rend une erreur interne Nakama, sans détail. Le client la traite comme une indisponibilité et passe hors connexion.
- Les noms de champs sont sensibles à la casse. `api_version` s'écrit `MAJEUR.MINEUR` en entiers décimaux ; une valeur mal formée donne `INVALID_ARGUMENT`.
- Tant que le joueur n'a pas choisi de pseudonyme, `display_name` vaut le nom d'utilisateur généré par Nakama.
- Les profils sont écrits par le serveur seulement : un client ne peut ni créer, ni modifier, ni supprimer l'objet de stockage de son profil.

| Code | Sens |
|---|---|
| `UNAUTHENTICATED` | Pas de session valide |
| `INVALID_ARGUMENT` | Entrée absente, mal formée ou hors bornes |
| `NOT_FOUND` | Rencontre, escouade ou classement inconnu, ou appartenant à un autre joueur |
| `ALREADY_COMPLETED` | La rencontre a déjà été terminée |
| `EXPIRED` | Rencontre ou jeton d'entrée expiré |
| `RATE_LIMITED` | Plus de 30 demandes de rencontre dans l'heure |
| `IMPLAUSIBLE` | Le résumé de combat échoue à un contrôle de vraisemblance |
| `VERSION_MISMATCH` | Version majeure de l'API différente |
| `SQUAD_FULL` | L'escouade a déjà 4 joueurs |

| RPC | Erreurs possibles, en plus de `UNAUTHENTICATED` et `VERSION_MISMATCH` |
|---|---|
| `rpc_get_profile` | Aucune |
| `rpc_enter_cell` | `INVALID_ARGUMENT` |
| `rpc_request_encounter` | `INVALID_ARGUMENT`, `RATE_LIMITED` |
| `rpc_complete_encounter` | `INVALID_ARGUMENT`, `NOT_FOUND`, `ALREADY_COMPLETED`, `EXPIRED`, `IMPLAUSIBLE` |
| `rpc_create_squad` | `INVALID_ARGUMENT` |
| `rpc_join_squad` | `INVALID_ARGUMENT`, `NOT_FOUND`, `EXPIRED`, `SQUAD_FULL` |
| `rpc_get_leaderboard` | `INVALID_ARGUMENT` |

## rpc_get_profile

Crée le profil au premier appel.

```
entrée  {}
sortie  { "api_version": "1.0", "user_id": "uuid", "display_name": "Pseudo",
          "level": 3, "xp": 1240, "xp_next_level": 1800,
          "unlocked_weapons": [ "PISTOL", "ASSAULT_RIFLE" ],
          "best_streak": 310, "total_kills": 57,
          "excluded_from_leaderboards": false }
```

`xp` est le total cumulé. `xp_next_level` est le total à atteindre pour le niveau suivant, absent au niveau maximal.

## rpc_enter_cell

```
entrée  { "cell": "891f1d48a37ffff" }
sortie  { "api_version": "1.0", "cell": "891f1d48a37ffff", "threat_level": 3,
          "period_ends_at": "2026-12-01T12:30:00Z" }
```

`threat_level` vaut de 1 à 5. `INVALID_ARGUMENT` si `cell` n'est pas un index H3 valide de résolution 9.

## rpc_request_encounter

```
entrée  { "cell": "891f1d48a37ffff", "playable_area_m2": 34.5, "device_tier": "A" }
sortie  { "api_version": "1.0", "encounter_id": "uuid", "seed": 1234567890,
          "threat_level": 3, "wave": 1,
          "robots": [ { "robot_id": 1, "type": "SOLDIER" } ],
          "pickups": [ { "pickup_id": 1, "type": "MEDKIT" } ],
          "expires_at": "2026-12-01T12:00:00Z" }
```

- `cell` peut être absente ou vide quand la localisation est refusée : la menace vaut alors 2 et aucune cellule n'est enregistrée.
- `playable_area_m2` est strictement positif. `device_tier` vaut `A`, `B`, `C` ou `D`. Le serveur garde le niveau avec la rencontre. Une rencontre de niveau `D` (appareil sans ARCore, ADR 0016) crédite l'expérience et la progression mais n'écrit dans aucun classement ; une série qui contient une rencontre de niveau `D` n'entre pas dans le classement de la meilleure série.
- `streak_ended` (booléen, facultatif, faux par défaut) : le client l'envoie à vrai quand le joueur est mort depuis sa dernière rencontre réglée sans que le serveur l'ait appris, c'est-à-dire dans un groupe joué hors connexion. Le serveur termine alors la série, dans la même transaction, avant de rendre la rencontre : une rencontre nouvelle repart en `wave` 1 ; une rencontre en cours redélivrée garde ses champs, mais sera créditée dans la nouvelle série. Le champ vaut `true` ou `false` ; toute autre valeur, `null` compris, donne `INVALID_ARGUMENT` (ADR 0006, ADR 0007).
- `seed` tient dans un entier signé de 63 bits, pour rester exact en JSON et dans la colonne `BIGINT`.
- `wave` est le rang du groupe dans la série en cours, à partir de 1.
- Un objet de type `WEAPON_CRATE` porte en plus `"weapon"`.
- `expires_at` vaut l'émission plus une heure.

## rpc_complete_encounter

```
entrée  { "encounter_id": "uuid", "duration_ms": 48200, "shots_fired": 61,
          "kills": [ { "robot_id": 1, "weapon": "PISTOL", "weak_point": false,
                       "at_ms": 12040 } ],
          "damage_taken": 38, "died": false }
sortie  { "api_version": "1.0", "points": 55, "xp_total": 1240, "level": 3,
          "streak_score": 310, "multiplier": 1.4, "unlocked": [ "ASSAULT_RIFLE" ] }
```

Le score est recalculé par le serveur à partir de la composition délivrée ; le client n'envoie aucun point. `NOT_FOUND` couvre aussi la rencontre délivrée à un autre joueur. Un rejet `IMPLAUSIBLE` passe la rencontre à l'état `rejected` et ajoute une ligne à `plausibility_flags`.

## rpc_create_squad

```
entrée  { "cell": "891f1d48a37ffff" }
sortie  { "api_version": "1.0", "match_id": "id.nakama", "join_token": "opaque",
          "join_token_expires_at": "2026-12-01T12:02:00Z" }
```

Le jeton vaut 2 minutes. Il est en base64url sans remplissage, 43 caractères au plus, et à usage unique : la première entrée réussie le consomme (ADR 0011). `cell` suit la même règle que pour `rpc_request_encounter`. Tout membre d'un match ouvert, l'hôte courant compris, qui rappelle ce RPC obtient un nouveau jeton de ce même match au lieu d'un nouveau match (ADR 0008).

## rpc_join_squad

```
entrée  { "join_token": "opaque" }
sortie  { "api_version": "1.0", "match_id": "id.nakama" }
```

Le client rejoint ensuite le match par le socket Nakama. `NOT_FOUND` si le jeton est inconnu ou le match fermé.

## rpc_get_leaderboard

```
entrée  { "kind": "WEEKLY", "cursor": "" }
sortie  { "api_version": "1.0", "kind": "WEEKLY",
          "entries": [ { "rank": 1, "user_id": "uuid", "display_name": "Pseudo", "score": 9120 } ],
          "own": { "rank": 42, "user_id": "uuid", "display_name": "Moi", "score": 1310 },
          "next_cursor": "opaque" }
```

`kind` vaut `WEEKLY` (somme des points de la semaine, remise à zéro le lundi à 00:00 UTC) ou `BEST_STREAK`. Une page contient 50 entrées au plus. `cursor` vide demande la première page ; `next_cursor` est vide à la dernière. `own` est absent si le joueur n'est pas classé.

## Règlement d'une rencontre (ADR 0005)

- **Une rencontre ouverte par joueur.** `rpc_request_encounter` redélivre à l'identique la rencontre en cours du joueur tant qu'elle n'est pas échue (`encounter_id`, `seed`, `robots`, `pickups`, `wave`, `threat_level`, `expires_at`), quelle que soit l'entrée, et sans compter dans la limite horaire. La limite compte les rencontres créées.
- **Ordre des appels.** Le client attend la réponse de `rpc_complete_encounter` avant de demander la rencontre suivante. S'il reçoit l'identifiant de la rencontre qu'il vient de terminer, il règle d'abord sa complétion puis redemande.
- **Rejeu.** `rpc_complete_encounter` rejoué avec le même résumé (mêmes valeurs, ordre des champs indifférent) sur une rencontre déjà terminée rend la sortie d'origine. Avec un autre résumé, ou sur une rencontre rejetée : `ALREADY_COMPLETED`. Sur une rencontre échue : `EXPIRED`. Le rejeu ne crédite jamais deux fois.
- **Origine des durées.** `duration_ms` et `at_ms` se comptent depuis le début du combat côté client. Le serveur refuse une durée supérieure au temps écoulé depuis qu'il a délivré la rencontre, à 2 s près.
- **Fin de série côté serveur.** La série se termine quand un résumé accepté porte `died: true`, quand une rencontre arrive à échéance sans avoir été terminée, ou quand un résumé est rejeté `IMPLAUSIBLE`. Après une mort, la réponse porte le score atteint par la série et `multiplier` à 1.0.
- **Résumé partiel.** Un résumé sans mort dont les kills ne couvrent pas toute la composition est crédité pour ses kills, mais `wave` n'avance pas.
- **Règles de vraisemblance** inscrites dans `plausibility_flags.rule` : `kill_count`, `unknown_robot`, `duplicate_robot`, `weapon_locked`, `min_duration`, `fire_rate`, `shots_fired`, `shots_excess`, `duration_exceeds_elapsed`, `kill_order`. La liste peut s'allonger.

## rpc_export_data

```
entrée  {}
sortie  { "api_version": "1.0", "exported_at": "2026-12-02T10:00:00Z",
          "account": { "user_id": "uuid", "display_name": "Pseudo", "username": "aBcDeFgHiJ",
                       "created_at": "2026-12-01T09:00:00Z", "updated_at": "2026-12-01T09:05:00Z",
                       "linked": [ "device" ], "device_count": 1 },
          "profile": { "level": 3, "xp": 1240, "unlocked_weapons": [ "PISTOL", "ASSAULT_RIFLE" ],
                       "best_streak": 310, "total_kills": 57, "excluded_from_leaderboards": false,
                       "streak": { "kills": 12, "score": 310, "groups": 3, "loaned_weapons": [ "SNIPER_RIFLE" ] },
                       "created_at": "2026-12-01T09:00:01Z", "updated_at": "2026-12-01T12:01:00Z" },
          "encounters": [ { "encounter_id": "uuid", "issued_at": "2026-12-01T12:00:00Z", "status": "completed",
                            "cell": "891f1d48a37ffff", "points": 55, "seed": 1234567890, "wave": 1,
                            "composition": { "robots": [ { "robot_id": 1, "type": "SOLDIER" } ], "pickups": [] },
                            "expires_at": "2026-12-01T13:00:00Z", "completed_at": "2026-12-01T12:01:00Z",
                            "result": { "kills": 1, "duration_ms": 48200, "shots_fired": 61, "damage_taken": 38,
                                        "died": false, "summary_sha256": "hex", "output": { "points": 55 } } } ],
          "plausibility_flags": [ { "rule": "min_duration", "created_at": "2026-12-01T12:05:00Z",
                                    "detail": { "encounter_id": "uuid", "detail": { } } } ],
          "leaderboard_records": [ { "leaderboard_id": "weekly", "score": 1310, "subscore": 0,
                                     "created_at": "…", "updated_at": "…", "expires_at": "2026-12-07T00:00:00Z" } ],
          "storage_objects": [ { "collection": "profile", "key": "profile", "value": { },
                                 "created_at": "…", "updated_at": "…" } ] }
```

Rend tout ce que le serveur détient sur le joueur, et sur lui seul, sauf les secrets de connexion (ADR 0013) : ni identifiant d'appareil, ni identifiant Apple ou Google, ni mot de passe. `linked` nomme les moyens de connexion (`device`, `apple`, `google`) et `device_count` le nombre d'appareils liés. Dans `profile`, `created_at` et `updated_at` sont absents tant que le joueur n'a pas d'état. Pour une rencontre : `cell` et `composition` sont absents quand ils ont été effacés (après 24 h) ou jamais donnés ; `points`, `completed_at` et `result` ne sont présents que pour une rencontre terminée ; `match_id` seulement pour une rencontre d'escouade. `result` est le résultat enregistré par le serveur : résumé de combat, son empreinte et la sortie rendue au client. `detail` d'un signalement est le détail chiffré du contrôle. Erreurs : celles communes à tous les RPC.

## Suppression du compte

Le client supprime le compte par l'API de compte de Nakama. Le serveur efface alors, pour ce joueur, toutes les données du jeu : état du joueur, rencontres, signalements de vraisemblance, lignes de classement, objet de profil. Rien ne survit à la suppression.

## Erreurs de match

Le serveur de match envoie `MatchError` (code d'opération 16) au seul émetteur d'un message refusé ; le message refusé n'a aucun effet (ADR 0008). `code` prend une de ces valeurs :

| Code | Sens |
|---|---|
| `INVALID_MESSAGE` | Code d'opération inconnu ou octets illisibles |
| `RATE_LIMITED` | L'émetteur dépasse la limite de messages par seconde |
| `WRONG_PHASE` | Message sans objet dans la phase en cours |
| `NOT_HOST` | Message réservé à l'hôte envoyé par un autre membre |
| `NOT_ALIVE` | Le joueur concerné n'est pas en vie (à terre, en récupération, en pause) |
| `UNKNOWN_ROBOT` | Robot inconnu ou non placé |
| `ROBOT_DESTROYED` | Robot déjà détruit |
| `UNKNOWN_SHOT` | `DamageReport` qui ne correspond à aucun tir de robot en attente vers l'émetteur |
| `DUPLICATE_SHOT` | `shot_seq` déjà vu ou décroissant pour cette connexion |
| `FIRE_RATE` | Tir plus rapide que la cadence de l'arme, ou trop tôt après un changement d'arme |
| `NO_AMMO` | Chargeur et réserve vides selon le compte du serveur |
| `WEAPON_LOCKED` | Arme non débloquée au niveau du joueur, ou hors énumération |
| `IMPLAUSIBLE_DISTANCE` | Origine, distance ou direction du tir incompatibles avec les positions connues |
| `UNKNOWN_PICKUP` | Objet inconnu ou déjà ramassé |
| `PICKUP_TOO_FAR` | Objet hors de portée de la dernière position plausible |
| `PICKUP_REFUSED` | Ramassage sans objet (vie pleine, réserve pleine) |
| `PLACEMENT_REFUSED` | Objet proposé par l'hôte hors des règles de l'annexe A |

## Pseudonyme

Le pseudonyme se change par l'API de compte de Nakama (`PUT /v2/account`, champ `display_name`) ; aucun autre champ du compte n'est modifiable, et un champ envoyé vide est ignoré. Il est enregistré normalisé (NFC, espaces de tête et de fin retirés, espaces intérieurs réduits à un) et compte 3 à 20 caractères : lettres `a-z` et `A-Z`, lettres latines accentuées dont la décomposition donne une lettre ASCII (plus `œ`, `æ`, `ß`), chiffres, espace et `-_.'`, avec au moins une lettre, et aucun terme de la liste du serveur. Un refus est une réponse HTTP 400 dont `message` vaut `PSEUDONYM_LENGTH`, `PSEUDONYM_CHARACTERS`, `PSEUDONYM_FORBIDDEN` ou, pour un autre champ, `ACCOUNT_FIELD_READ_ONLY`. Le nom d'utilisateur est toujours tiré par le serveur. Les données d'un fournisseur (adresse, nom, photo Apple ou Google) ne sont jamais enregistrées.

## API standard de Nakama

Le client n'utilise de l'API de Nakama que : connexion par appareil, Apple ou Google ; rafraîchissement et fin de session ; lecture, mise à jour (pseudonyme seulement) et suppression du compte ; liaison et déliaison Apple, Google et appareil ; RPC ; au socket, entrée dans un match, ses données et sa sortie. Toutes les autres API (utilisateurs, amis, groupes, classements et tournois, stockage, liste des matchs, matchmaker, groupes de jeu, canaux, statuts, notifications, autres moyens de connexion, achats) répondent HTTP 403 avec `message` `API_DISABLED`, ou, au socket, une erreur `API_DISABLED` qui ne ferme pas la connexion (ADR 0013).

## Correspondance avec Game.Core

`core/Runtime/Contracts/Backend.cs` porte ces RPC côté client : une méthode de `IBackend` par RPC (l'export, `rpc_export_data`, sera ajouté au contrat C# avec l'écran Réglages), un type par entrée et par sortie, `BackendErrorCode` pour les codes d'erreur.
