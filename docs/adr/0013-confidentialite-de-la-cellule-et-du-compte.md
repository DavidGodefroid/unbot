# ADR 0013 — Confidentialité de la cellule et du compte

- Statut : acceptée
- Date : 2026-12-03
- Décidée par : l'orchestrateur
- Modifie : `docs/spec.md` (section 6 « Niveau de menace », annexe D sur la rétention de `cell_state`), `docs/rpc.md` (`rpc_export_data`, pseudonyme, API standard de Nakama), `balance/schema/progression.schema.json` et `balance/progression.json` (ajout de `cell_state_retention_minutes`)

## Contexte

La section 7 promet que la position du joueur ne quitte l'appareil que sous forme de cellule, effacée de ses rencontres après 24 h, et que rien d'autre que l'identifiant, le pseudonyme, la progression et les scores n'est gardé. La relecture des PR de confidentialité (#437 à #456) a montré par l'exécution :

1. **La cellule reste retrouvable.** Tant que `cell_state` est gardée 7 jours, ses lignes de la période où une rencontre a été délivrée désignent les cellules candidates, souvent une seule quand il y a peu de joueurs. La remise à zéro des compteurs ajoutée par #446 crée en plus une jointure exacte par `xmin`. Enfin, `hash(cell, period)` est public et sans sel : la graine, la vague, les kills et les points d'une rencontre désignent un seul niveau de menace dans 82 % des cas, et une dizaine de rencontres dans la même cellule suffit à l'isoler.
2. **L'export rendait un secret de connexion.** L'identifiant d'appareil, avec la clé publique du serveur, rouvre une session sur le compte : un jeton volé ou un fichier d'export partagé donnait un accès permanent.
3. **Le stockage de Nakama reste ouvert entre joueurs** : un client modifié peut y poser des objets publics, lus par d'autres.

La menace ne relit que la période précédente de 30 minutes : rien dans le jeu n'a besoin de garder `cell_state` plus d'une heure.

## Décision

1. **Rétention de `cell_state` : une heure** (deux périodes), réglée par `cell_state_retention_minutes` dans `balance/progression.json`, qui prime sur `cell_state_retention_days` (gardé au contrat, plus lu par le serveur). La purge tourne toutes les 10 minutes. `ClearCells` ne réécrit plus `cell_state`.
2. **Sel de la menace.** `hash(sel, cell, period)`, où le sel est un secret du serveur (variable d'environnement, jamais dans Git, obligatoire en production ; une valeur de développement figurant dans `.env.example` est refusée hors développement). Deux joueurs dans la même cellule voient toujours la même menace. Changer le sel change toutes les menaces : on ne le change pas en cours de semaine.
3. **Export sans secret de connexion.** `rpc_export_data` rend tout ce que le serveur détient sur le joueur, sauf les identifiants d'appareil, les identifiants Apple et Google et le mot de passe : il rend `linked` et `device_count`.
4. **API standard de Nakama.** Le stockage rejoint les API fermées (`API_DISABLED`) ; le profil reste écrit par le serveur seul.
5. **Pseudonyme.** Seuls `a-z`, `A-Z`, les lettres latines dont la décomposition donne une lettre ASCII (plus `œ`, `æ`, `ß`), les chiffres, l'espace et `-_.'` sont admis : les formes pleine chasse, petites capitales et lettres sans décomposition (`ı`, `ſ`, `ł`, `ø`) sont refusées. La liste de termes refusés et les bornes de 3 à 20 caractères sont des propositions à valider par l'humain.
6. **Comptes existants.** Une passe idempotente au démarrage et dans le balayage retire l'adresse et la photo, et remplit un pseudonyme vide par le nom d'utilisateur.

## Conséquences

- `docs/privacy.md` (lot `docs`) dit que la cellule est effacée de la rencontre après 24 h et que les compteurs par cellule le sont après une heure.
- Le serveur (#273, #275, #276, #277, #423) applique ces règles ; le test de l'export vérifie l'ABSENCE des identifiants de connexion.
- La statistique par cellule sur plusieurs jours n'existe plus : aucune fonction du jeu ne s'en servait.
