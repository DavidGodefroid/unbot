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
- Sans session du tout, Nakama répond lui-même 401 avant d'appeler le module : le client traite ce 401 comme `UNAUTHENTICATED`. Le module n'émet ce code que pour un appel sans joueur, par clé HTTP.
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
- `playable_area_m2` est strictement positif. `device_tier` vaut `A`, `B` ou `C`.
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

Le jeton vaut 2 minutes. `cell` suit la même règle que pour `rpc_request_encounter`. L'hôte peut rappeler ce RPC pour obtenir un nouveau jeton du même match tant qu'il en est membre.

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

## Correspondance avec Game.Core

`core/Runtime/Contracts/Backend.cs` porte ces RPC côté client : une méthode de `IBackend` par RPC, un type par entrée et par sortie, `BackendErrorCode` pour les codes d'erreur.
