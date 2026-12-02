# ADR 0011 — Colocalisation par QR : transmission du jeton, taille du code, appariement

- Statut : acceptée
- Date : 2026-12-03
- Décidée par : l'orchestrateur
- Modifie : `proto/match.proto` (ajout à `ColocSample`), `docs/rpc.md` (format et usage du jeton d'escouade)

## Contexte

La section 5 décrit la colocalisation en sept étapes : l'hôte affiche un QR contenant l'identifiant de match et le jeton d'entrée, le nouveau joueur le vise, le suivi d'images d'AR Foundation donne la pose du code. Le lot #22 (PR #308 à #319) et sa relecture ont montré quatre manques :

1. Le suivi d'images d'AR Foundation donne une pose, pas le contenu d'un code : le nouveau joueur ne peut pas lire l'identifiant et le jeton par ce moyen.
2. Le nouveau joueur ne connaît pas la taille physique du code, qu'ARKit exige et dont dépend la distance estimée.
3. L'échantillon de l'hôte est apparié à la réception, sans tenir compte de sa date ; un hôte qui tourne lentement passe le détecteur d'immobilité (rotation de 10 °/s avec 200 ms de latence : 22 cm d'erreur à 5 m).
4. Le format du jeton n'est fixé nulle part, et l'encodage du contenu peut échouer pour des valeurs admises.

## Décision

1. **Contenu du code.** Le QR est un lien `unbot://squad/1/<match_id>/<join_token>`. Le nouveau joueur le lit avec l'appareil photo du système, qui ouvre Unbot ; Unbot appelle `rpc_join_squad`, puis régénère le même motif pour le suivre par le suivi d'images. Aucune lecture des pixels de la caméra par l'appli, aucune bibliothèque de décodage ajoutée. Le masque QR est fixé (masque 0) pour que l'hôte et le nouveau joueur produisent exactement le même motif, quelle que soit la version de l'appli.
2. **Jeton.** `join_token` est en base64url sans remplissage, 43 caractères au plus. Il est à usage unique : le serveur le consomme à la première entrée réussie. L'hôte voit alors un nouveau code s'afficher pour le joueur suivant. Le jeton expire toujours au bout de 2 minutes.
3. **Taille.** `ColocSample` reçoit `float qr_side_m = 6` : le côté du code affiché, en mètres. Le nouveau joueur attend le premier échantillon de l'hôte avant d'enregistrer l'image de référence.
4. **Appariement.** Une observation du nouveau joueur n'est appariée qu'à un échantillon de l'hôte dont `server_time_ms`, converti par l'estimation d'horloge du transport, est à moins de 150 ms de la date de l'image. L'immobilité de l'hôte se juge sur l'accéléromètre ET sur sa pose AR (moins de 5 mm et 0,3° sur 0,5 s).
5. **Inclinaison.** Une fenêtre est rejetée si l'inclinaison relative moyenne des deux repères, prise comme vecteur, dépasse 1°.
6. **Resynchronisation.** Elle n'utilise pas de jeton : l'hôte affiche `unbot://squad/1/<match_id>/resync`, que seuls les membres connectés acceptent, et qui ne déclenche aucun appel `rpc_join_squad`.

## Conséquences

- `docs/rpc.md` fixe l'alphabet et l'usage unique du jeton ; le serveur de match (#20) consomme le jeton à l'entrée.
- Le lien d'un schéma personnalisé peut être revendiqué par une autre appli. Le jeton à usage unique et de 2 minutes en limite la portée. Un lien `https` vérifié (Universal Links, App Links) exige un domaine : décision humaine, notée dans `docs/status.md`.
- Certains appareils photo Android ne lisent pas les QR : à mesurer au test sur appareil de M5. En repli, l'écran Escouade permet de saisir le lien.
- L'écran Escouade (présentation) et le câblage du lien profond dans `Game.App` font partie du lot #22.
