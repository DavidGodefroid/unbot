-- Index des tâches et des contrôles ajoutés avec les RPC de rencontre (issue #18).
-- Aucune colonne ni contrainte ne change : le contrat de l'annexe D reste tel quel.

-- Rétention : la tâche qui efface encounters.cell après 24 h ne parcourt que les lignes
-- qui ont encore une cellule.
CREATE INDEX IF NOT EXISTS encounters_cell_issued ON encounters (issued_at) WHERE cell IS NOT NULL;

-- Rétention : la tâche qui marque « expired » ne parcourt que les rencontres en cours.
CREATE INDEX IF NOT EXISTS encounters_issued_expires ON encounters (expires_at) WHERE status = 'issued';

-- Vraisemblance : compte des échecs d'un compte sur 24 h.
CREATE INDEX IF NOT EXISTS plausibility_flags_user_created ON plausibility_flags (user_id, created_at DESC);
