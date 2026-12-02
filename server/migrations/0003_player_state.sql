-- Règlement transactionnel des rencontres (issue #18). La vérité du joueur est en SQL :
-- une rencontre est réglée dans UNE transaction qui verrouille sa ligne puis celle du
-- joueur (toujours dans cet ordre), sans état intermédiaire observable.
-- Les tables de l'annexe D gardent leurs colonnes ; celles-ci sont ajoutées.

-- État du joueur qui fait foi : expérience, série en cours, armes prêtées, records.
-- Le niveau et les armes débloquées se recalculent à partir de xp. L'objet de profil du
-- stockage Nakama n'en est qu'une copie. Aucune cellule, aucune coordonnée.
CREATE TABLE IF NOT EXISTS player_state (
  user_id                    UUID PRIMARY KEY,
  xp                         BIGINT NOT NULL DEFAULT 0 CHECK (xp >= 0),
  streak_kills               INT NOT NULL DEFAULT 0 CHECK (streak_kills >= 0),    -- robots détruits dans la série
  streak_score               BIGINT NOT NULL DEFAULT 0 CHECK (streak_score >= 0),
  streak_groups              INT NOT NULL DEFAULT 0 CHECK (streak_groups >= 0),   -- groupes entièrement détruits
  loaned_weapons             JSONB NOT NULL DEFAULT '[]'::jsonb,                  -- prêtées jusqu'à la fin de la série
  best_streak                BIGINT NOT NULL DEFAULT 0 CHECK (best_streak >= 0),
  total_kills                BIGINT NOT NULL DEFAULT 0 CHECK (total_kills >= 0),
  excluded_from_leaderboards BOOLEAN NOT NULL DEFAULT false,
  created_at                 TIMESTAMPTZ NOT NULL DEFAULT now(),
  updated_at                 TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- Instant où une rencontre est passée à « completed » : il range ses points dans une
-- semaine du classement hebdomadaire. NULL pour les autres états.
ALTER TABLE encounters ADD COLUMN IF NOT EXISTS completed_at TIMESTAMPTZ;
-- Kills ajoutés à cell_state dans la transaction de complétion ; NULL : aucun (rencontre
-- sans cellule, ou pas terminée).
ALTER TABLE encounters ADD COLUMN IF NOT EXISTS cell_kills_applied INT;

-- Un joueur n'a qu'une rencontre « issued » à la fois : la base le garantit. Une demande
-- qui en trouve une la redélivre.
-- Une base peuplée avant cette migration peut en porter plusieurs par joueur : seule la
-- plus récente reste ouverte, les autres sont des abandons et passent à « expired », sans
-- quoi la création de l'index échouerait.
UPDATE encounters AS older SET status = 'expired'
WHERE older.status = 'issued' AND older.user_id IS NOT NULL AND EXISTS (
  SELECT 1 FROM encounters AS newer
  WHERE newer.user_id = older.user_id AND newer.status = 'issued'
    AND (newer.issued_at, newer.id) > (older.issued_at, older.id));
CREATE UNIQUE INDEX IF NOT EXISTS encounters_one_issued_per_user ON encounters (user_id) WHERE status = 'issued';

-- Classement hebdomadaire : somme des points des rencontres terminées depuis lundi.
CREATE INDEX IF NOT EXISTS encounters_user_completed ON encounters (user_id, completed_at) WHERE status = 'completed';

-- File des projections à refaire pour un joueur (classements Nakama, copie du profil dans
-- le stockage Nakama). Une ligne est ajoutée dans la transaction qui change l'état du
-- joueur et retirée par celle qui applique la projection : la valeur écrite est toujours
-- recalculée à partir des tables ci-dessus, ce n'est jamais un incrément.
CREATE TABLE IF NOT EXISTS derived_pending (
  id          BIGSERIAL PRIMARY KEY,
  user_id     UUID NOT NULL,
  kind        TEXT NOT NULL CHECK (kind IN ('profile', 'weekly', 'best_streak')),
  enqueued_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS derived_pending_user ON derived_pending (user_id);

-- Le niveau de menace n'est pas gardé dans la composition : c'est un hachage public de
-- (cellule, période), qu'une série de rencontres suffirait à inverser pour retrouver la
-- cellule effacée après 24 h. Les lignes écrites avant cette migration le perdent.
UPDATE encounters SET composition = composition - 'threat_level' WHERE composition ? 'threat_level';
