-- Contrat : docs/spec.md, annexe D. Une migration fusionnée n'est jamais réécrite,
-- seulement complétée par une migration suivante.

CREATE TABLE IF NOT EXISTS encounters (
  id            UUID PRIMARY KEY,
  user_id       UUID,
  match_id      TEXT,
  cell          TEXT,                      -- vidé après 24 h
  seed          BIGINT NOT NULL,
  wave          INT NOT NULL,
  composition   JSONB NOT NULL,
  issued_at     TIMESTAMPTZ NOT NULL DEFAULT now(),
  expires_at    TIMESTAMPTZ NOT NULL,
  status        TEXT NOT NULL DEFAULT 'issued',   -- issued, completed, expired, rejected
  result        JSONB,
  CHECK (user_id IS NOT NULL OR match_id IS NOT NULL)
);
CREATE INDEX IF NOT EXISTS encounters_user_issued ON encounters (user_id, issued_at DESC);

CREATE TABLE IF NOT EXISTS cell_state (
  cell            TEXT NOT NULL,
  period_start    TIMESTAMPTZ NOT NULL,
  threat_level    SMALLINT NOT NULL CHECK (threat_level BETWEEN 1 AND 5),
  kills_in_period INT NOT NULL DEFAULT 0,
  PRIMARY KEY (cell, period_start)
);

CREATE TABLE IF NOT EXISTS plausibility_flags (
  id         BIGSERIAL PRIMARY KEY,
  user_id    UUID NOT NULL,
  rule       TEXT NOT NULL,
  detail     JSONB,
  created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
