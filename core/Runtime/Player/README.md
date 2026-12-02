# Game.Core.Player — règles fixées là où la spec est muette

Ces règles complètent `docs/spec.md` (section 2 et annexe A). Elles servent au solo et doivent être
reprises à l'identique par le serveur de match (`server/`). Toutes les valeurs chiffrées viennent de
`balance/player.json`, `balance/robots.json`, `balance/progression.json` et `balance/weapons.json`.

## Vie et régénération (`PlayerHealth`)

- Le délai de régénération (4 s) compte depuis le dernier dégât, à couvert ou non. Passé ce délai, la
  vie ne remonte que pendant le temps passé à couvert.
- Le pas qui franchit le délai ne régénère que pour la part de temps au-delà du délai : le résultat ne
  dépend pas de la fréquence des pas.
- La régénération s'arrête au plafond (50) et ne touche jamais une vie déjà au-dessus.
- Une trousse rend `medkit.heal_fraction` (de `balance/pickups.json`) de la vie maximale, sans la
  dépasser ; avec la valeur de départ (1), toute la vie.
- Une trousse n'est consommée que si le joueur est en vie, hors pause, et pas déjà à vie pleine.
- Dégâts et trousse sont ignorés à terre, en récupération et en pause.
- `HealthPoints` (entier pour l'affichage et le réseau) est l'entier inférieur de la vie, au moins 1
  tant que la vie n'est pas nulle.

## Mort, à terre, relève

- Solo : vie à zéro = mort immédiate, puis récupération (60 s) et retour en vie pleine.
- Escouade : vie à zéro = à terre (45 s). Sans relève à la fin, même règle qu'en solo.
- Relève : un coéquipier à une distance **strictement inférieure** à 2 m pendant 3 s continues. À 2 m
  exactement, la progression retombe à zéro.
- À chaque pas, la relève est évaluée avant les minuteries : si le maintien aboutit au pas même où le
  temps à terre expire, le joueur est relevé.
- La vie rendue par une relève n'est pas chiffrée : c'est un paramètre, en attendant une clé de
  `balance/player.json` ajoutée par ADR.
- La série n'est perdue qu'à la mort effective. Un joueur mis à terre puis relevé garde sa série.
- Un pas plus long que le temps restant d'une minuterie reporte le reliquat sur l'état suivant.
- La pause ne gèle que l'état « en vie » (dégâts, soin, régénération, délai). Les minuteries « à terre »
  et « récupération » continuent de courir.

## Série et score (`StreakScore`)

- Multiplicateur = `min(plafond, 1 + bonus × robots déjà détruits dans la série)`, appliqué **avant**
  l'incrément : le premier robot rapporte ×1,0, le deuxième ×1,1 ; le plafond ×3 vaut à partir du 21e.
- Calcul en entiers : les taux sont convertis en dix-millièmes (`round(taux × 10000)`), puis
  `points = (base × taux + 5000) / 10000` en division entière, soit un arrondi au plus proche, la demie
  vers le haut (25 × 1,1 = 27,5 donne 28).
- Assistance : `(points du tireur × 3000 + 5000) / 10000`, sur les points du tireur multiplicateur
  compris. Elle entre dans le score de série du coéquipier sans faire monter son multiplicateur.
- Un joueur à terre, en récupération ou en pause ne marque ni points ni assistance.
- Score affiché et score enregistré : `Score` et le multiplicateur comptent tous les robots détruits de
  la série, hors connexion compris. `RecordedScore` n'en garde que les points marqués dans des rencontres
  créditées par le serveur (annexe A : « seules les rencontres validées par le serveur comptent »).
- Le meilleur score de série suit le score ENREGISTRÉ de la série en cours. Il ne redescend que si le
  serveur refuse une rencontre dont les points avaient été comptés d'avance (`Unrecord`).
- Hors connexion, rien n'est enregistré : ni meilleur score, ni expérience, ni niveau.
- Le serveur fait foi. Quand il crédite une rencontre, `Reconcile` reporte sur la série l'écart entre
  son score et celui compté localement à la fin de cette rencontre, et reprend son multiplicateur (les
  robots détruits hors connexion ne comptent donc plus dans le multiplicateur une fois reconnecté).
  Au plafond, le multiplicateur ne dit plus combien de robots ont été détruits : le compte local est gardé.

## Progression (`Progression`)

- Expérience gagnée = `(points × round(xp_per_point × 10000) + 5000) / 10000`, même arrondi.
- Total cumulé pour atteindre le niveau L : `facteur × L × (L − 1) / 2` (300, 900, 1 800…).
- Au niveau maximal, l'expérience continue de s'accumuler sans faire monter le niveau ; le total sature
  au lieu de déborder.
- Une arme est débloquée quand le niveau atteint son `unlock_level` ; les armes prêtées relèvent de
  l'arsenal.
- `AddPoints` est une prédiction locale ; `SetConfirmed` pose le total et le niveau rendus par le
  serveur. Un niveau confirmé plus haut émet les événements de niveau et de déblocage manquants ; un
  niveau plus bas est pris sans événement, et une arme débloquée le reste.
