package encounter

import (
	"context"
	"database/sql"
	"encoding/json"
	"time"
)

// ExportedRecord est une ligne de classement Nakama du joueur (table leaderboard_record).
type ExportedRecord struct {
	Leaderboard, Username string
	Score, Subscore       int64
	NumScore, MaxNumScore int64
	Metadata              json.RawMessage // nil : objet vide
	CreatedAt, UpdatedAt  time.Time
	ExpiresAt             *time.Time // nil : sans échéance (meilleure série)
}

// ExportedObject est un objet de stockage Nakama du joueur (table storage) : la copie de
// son profil, et ce qu'il aurait écrit lui-même dans une collection libre.
type ExportedObject struct {
	Collection, Key      string
	Value                json.RawMessage
	Read, Write          int
	CreatedAt, UpdatedAt time.Time
}

type exportRecord struct {
	Leaderboard string          `json:"leaderboard_id"`
	Username    string          `json:"username,omitempty"`
	Score       int64           `json:"score"`
	Subscore    int64           `json:"subscore"`
	NumScore    int64           `json:"num_score"`
	MaxNumScore int64           `json:"max_num_score"`
	Metadata    json.RawMessage `json:"metadata,omitempty"`
	CreatedAt   string          `json:"created_at"`
	UpdatedAt   string          `json:"updated_at"`
	ExpiresAt   string          `json:"expires_at,omitempty"`
}

type exportObject struct {
	Collection string          `json:"collection"`
	Key        string          `json:"key"`
	Value      json.RawMessage `json:"value"`
	Read       int             `json:"permission_read"`
	Write      int             `json:"permission_write"`
	CreatedAt  string          `json:"created_at"`
	UpdatedAt  string          `json:"updated_at"`
}

// exportNakama met en forme les lignes de classement et les objets de stockage.
func exportNakama(data Export) ([]exportRecord, []exportObject) {
	records, objects := make([]exportRecord, 0, len(data.Records)), make([]exportObject, 0, len(data.Objects))
	for _, r := range data.Records {
		records = append(records, exportRecord{
			Leaderboard: r.Leaderboard, Username: r.Username, Score: r.Score, Subscore: r.Subscore, NumScore: r.NumScore,
			MaxNumScore: r.MaxNumScore, Metadata: r.Metadata, CreatedAt: rfc3339(&r.CreatedAt), UpdatedAt: rfc3339(&r.UpdatedAt),
			ExpiresAt: rfc3339(r.ExpiresAt),
		})
	}
	for _, o := range data.Objects {
		objects = append(objects, exportObject{
			Collection: o.Collection, Key: o.Key, Value: o.Value, Read: o.Read, Write: o.Write,
			CreatedAt: rfc3339(&o.CreatedAt), UpdatedAt: rfc3339(&o.UpdatedAt),
		})
	}
	return records, objects
}

// readNakama lit dans la transaction de l'export les lignes de classement et les objets
// de stockage du joueur, dans les tables de Nakama 3.42.0.
func readNakama(ctx context.Context, tx *sql.Tx, userID string) ([]ExportedRecord, []ExportedObject, error) {
	rows, err := tx.QueryContext(ctx, `SELECT leaderboard_id, COALESCE(username, ''), score, subscore, num_score, max_num_score,
			metadata::text, create_time, update_time, NULLIF(expiry_time, 'epoch')
		FROM leaderboard_record WHERE owner_id = $1::uuid ORDER BY leaderboard_id, expiry_time`, userID)
	if err != nil {
		return nil, nil, err
	}
	defer func() { _ = rows.Close() }()
	var records []ExportedRecord
	for rows.Next() {
		var r ExportedRecord
		var metadata sql.NullString
		var expiry sql.NullTime
		if err := rows.Scan(&r.Leaderboard, &r.Username, &r.Score, &r.Subscore, &r.NumScore, &r.MaxNumScore, &metadata,
			&r.CreatedAt, &r.UpdatedAt, &expiry); err != nil {
			return nil, nil, err
		}
		r.Metadata = raw(metadata)
		if expiry.Valid {
			r.ExpiresAt = &expiry.Time
		}
		records = append(records, r)
	}
	if err := rows.Err(); err != nil {
		return nil, nil, err
	}
	objects, err := tx.QueryContext(ctx, `SELECT collection, key, value::text, read, write, create_time, update_time
		FROM storage WHERE user_id = $1::uuid ORDER BY collection, key`, userID)
	if err != nil {
		return nil, nil, err
	}
	defer func() { _ = objects.Close() }()
	var out []ExportedObject
	for objects.Next() {
		var o ExportedObject
		var value string
		if err := objects.Scan(&o.Collection, &o.Key, &value, &o.Read, &o.Write, &o.CreatedAt, &o.UpdatedAt); err != nil {
			return nil, nil, err
		}
		o.Value = json.RawMessage(value)
		out = append(out, o)
	}
	return records, out, objects.Err()
}
