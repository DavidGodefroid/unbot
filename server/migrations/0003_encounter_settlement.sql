-- Complétion idempotente des rencontres et vie privée (issue #18, corrections de relecture).
-- Aucune colonne ni contrainte ne change : le contrat de l'annexe D reste tel quel.

-- Écritures dérivées d'une rencontre terminée (classements, kills de cellule) : elles sont
-- notées en attente dans son résultat par les clés « boards_pending » et « cell_pending »,
-- retirées une à une. La complétion suivante du joueur et la tâche de rétention ne
-- parcourent que les rencontres qui en ont encore.
CREATE INDEX IF NOT EXISTS encounters_derived_pending ON encounters (user_id, issued_at)
  WHERE status = 'completed' AND (jsonb_exists(result, 'boards_pending') OR jsonb_exists(result, 'cell_pending'));

-- Une seule rencontre « issued » par joueur : la demande suivante ferme les précédentes.
CREATE INDEX IF NOT EXISTS encounters_user_open ON encounters (user_id) WHERE status = 'issued';

-- Le niveau de menace n'est plus gardé dans la composition : c'est un hachage public de
-- (cellule, période), qu'une série de rencontres suffirait à inverser pour retrouver la
-- cellule effacée après 24 h. Les lignes écrites avant cette migration le perdent.
UPDATE encounters SET composition = composition - 'threat_level' WHERE composition ? 'threat_level';
