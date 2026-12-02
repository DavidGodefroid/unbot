-- File des projections (derived_pending) : reprise différée et équitable (ADR 0005,
-- complément après la troisième relecture). Aucune colonne existante ne change.

-- Nombre de fois où la ligne a été réclamée par une application de projections.
ALTER TABLE derived_pending ADD COLUMN IF NOT EXISTS attempts INT NOT NULL DEFAULT 0;
-- Instant à partir duquel la ligne peut être réclamée. Réclamer une ligne le repousse
-- (délai croissant avec attempts) : c'est à la fois le bail de l'application en cours et
-- le délai avant la reprise si elle échoue ou si le serveur s'arrête. Une ligne appliquée
-- est supprimée. Un joueur dont la projection échoue ne retient donc pas les autres.
ALTER TABLE derived_pending ADD COLUMN IF NOT EXISTS next_attempt_at TIMESTAMPTZ NOT NULL DEFAULT now();

-- Rattrapage des joueurs déjà en échec : leurs lignes dues, l'échéance la plus ancienne
-- d'abord. Ils ne passent qu'après les joueurs dont aucune projection n'a encore échoué,
-- lus, eux, par la clé primaire à rebours (les plus récents en tête) : voir
-- SQLStore.PendingUsers.
CREATE INDEX IF NOT EXISTS derived_pending_due ON derived_pending (next_attempt_at, id);

