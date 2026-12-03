-- Niveau d'appareil des rencontres (ADR 0016, issue #580). Les colonnes existantes ne
-- changent pas ; celles-ci sont ajoutées.

-- Niveau déclaré par rpc_request_encounter. NULL pour les rencontres d'avant cette
-- migration et pour les rencontres d'escouade. Une rencontre « D » (sans ARCore) n'entre
-- dans aucun classement : ses points ne comptent pas dans la semaine.
ALTER TABLE encounters ADD COLUMN IF NOT EXISTS device_tier TEXT;
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'encounters_device_tier_check') THEN
    ALTER TABLE encounters ADD CONSTRAINT encounters_device_tier_check CHECK (device_tier IN ('A', 'B', 'C', 'D'));
  END IF;
END $$;

-- Vrai quand la série en cours contient une rencontre « D » : elle n'entre pas dans le
-- classement de la meilleure série, jusqu'à sa fin.
ALTER TABLE player_state ADD COLUMN IF NOT EXISTS streak_unranked BOOLEAN NOT NULL DEFAULT false;
-- Ce que la série en cours a ajouté à best_streak, qui le rend si la série devient hors
-- classement. 0 pour les joueurs existants : leur série en cours ne contient aucune
-- rencontre « D », et le record qu'elle a pu établir reste.
ALTER TABLE player_state ADD COLUMN IF NOT EXISTS best_streak_gain BIGINT NOT NULL DEFAULT 0 CHECK (best_streak_gain >= 0);
