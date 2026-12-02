# ADR 0005 — Règlement des rencontres : vérité en SQL, effets dérivés rejouables

- Statut : acceptée
- Date : 2026-12-02
- Décidée par : l'orchestrateur

## Contexte

La section 6 range le profil dans le stockage Nakama, les rencontres en SQL et les scores dans les classements Nakama. Terminer une rencontre touche les trois. Deux relectures indépendantes ont montré que des écritures séparées, même rattrapées par des marqueurs, laissent des états faux quand deux appels se croisent ou qu'une réponse est perdue : classement hebdomadaire crédité deux fois, rencontre à la fois rejetée et créditée, joueur honnête privé de sa série puis rejeté.

## Décision

1. **Une transaction SQL par RPC.** Une table `player_state` (expérience, série en cours, armes prêtées, meilleure série, kills, exclusion des classements) est la source de vérité. `rpc_complete_encounter` verrouille la rencontre puis l'état du joueur, contrôle, puis écrit tout ou rien : soit crédit et rencontre `completed` avec son résultat, soit rencontre `rejected` et signalement.
2. **Effets dérivés rejouables.** L'objet de profil du stockage Nakama, le classement hebdomadaire et celui de la meilleure série sont des copies recalculées depuis SQL et écrites par remplacement, jamais par incrément. Les écrire deux fois ou en retard donne le même résultat. Le classement hebdomadaire vaut la somme des points des rencontres terminées de la semaine en cours.
3. **Demande idempotente.** `rpc_request_encounter` redélivre la rencontre en cours du joueur si elle n'est pas échue ; il n'en crée une nouvelle que s'il n'y en a aucune. Une réponse perdue ne coûte rien. Il y a donc au plus une rencontre ouverte par joueur.
4. **Rejeu.** Une rencontre terminée, rejouée avec le même résumé, rend la sortie d'origine.
5. **Fin de série.** Côté serveur, la série se termine quand un résumé accepté déclare la mort, quand une rencontre arrive à échéance sans avoir été terminée, ou quand un résumé est rejeté. Rien d'autre ne la termine.

## Limite assumée

En solo, la mort est déclarée par le client et le serveur ne sait pas combien de robots ont pu être placés. Un client modifié peut donc garder sa série en ne déclarant jamais sa mort, ou en envoyant des résumés partiels. La section 11 accepte ce niveau de risque pour la v1 ; les points eux-mêmes restent bornés par les contrôles de vraisemblance et par la limite de demandes. Un résumé partiel n'augmente pas le budget du groupe suivant.

## Écart avec la section 6

- Le profil reste dans le stockage Nakama, comme le dit le modèle de données, mais en copie : la valeur qui fait foi est en SQL.
- La durée minimale d'une rencontre n'est pas la formule littérale (vie des robots divisée par les dégâts par seconde de l'arme la plus forte) : appliquée telle quelle, elle rejette des combats honnêtes qui alternent fusil de précision et autre arme. Le serveur calcule une borne plus permissive, vraie pour tout combat honnête (600 000 combats générés sans rejet par un relecteur indépendant ; le test du dépôt en rejoue 12 000 à chaque exécution), complétée par un contrôle de cadence.

## Conséquences

- `docs/rpc.md` précise le rejeu, la redélivrance et la fin de série.
- Le client attend la réponse de complétion avant de demander la rencontre suivante.

## Complément après la troisième relecture

- La progression vivant désormais en SQL, la suppression d'un compte doit effacer explicitement `player_state`, `encounters`, `plausibility_flags` et la file des effets dérivés : avant cette ADR, le stockage Nakama purgé avec le compte suffisait.
- Une projection pour un compte qui n'existe plus est abandonnée ; un joueur en échec ne bloque pas la file des autres.
- Bord de semaine : une rencontre terminée dans la dernière seconde de la semaine et projetée après lundi 00:00 UTC n'apparaît dans aucun classement hebdomadaire. Rien ne va dans la mauvaise semaine. Limite acceptée.
- `rpc_export_data` est ajouté au contrat (`docs/rpc.md`).
