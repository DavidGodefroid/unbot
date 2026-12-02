package loadtest

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"time"
)

// Client parle à Nakama par son API HTTP, comme le SDK Unity : authentification par
// identifiant d'appareil, puis RPC avec la session du joueur (docs/rpc.md). Il ne
// dépend d'aucune bibliothèque cliente : Nakama n'a pas de client Go officiel
// (docs/versions.md, « Points à trancher », n° 9).
type Client struct {
	BaseURL   string
	ServerKey string
	HTTP      *http.Client
	Recorder  *Recorder
}

// Session est un joueur authentifié.
type Session struct{ token string }

// Authenticate crée ou retrouve le compte de l'appareil deviceID (opération
// « authenticate »).
func (c *Client) Authenticate(ctx context.Context, deviceID string) (*Session, error) {
	body, _ := json.Marshal(map[string]string{"id": deviceID})
	start := time.Now()
	data, err := c.post(ctx, "/v2/account/authenticate/device?create=true", body, func(req *http.Request) {
		req.SetBasicAuth(c.ServerKey, "")
	})
	var out struct {
		Token string `json:"token"`
	}
	if err == nil {
		if err = json.Unmarshal(data, &out); err == nil && out.Token == "" {
			err = errors.New("authentification : pas de jeton")
		}
	}
	c.record(ctx, "authenticate", outcome(err, ""), time.Since(start))
	if err != nil {
		return nil, err
	}
	return &Session{token: out.Token}, nil
}

// RPC appelle le RPC id avec l'entrée in (sérialisée en JSON, nil pour une entrée vide)
// et décode sa sortie dans out (peut être nil). Rend le code d'erreur du contrat, vide
// en cas de succès ; err n'est non nil que pour un échec de transport.
func (c *Client) RPC(ctx context.Context, s *Session, id string, in, out any) (code string, err error) {
	payload := ""
	if in != nil {
		raw, err := json.Marshal(in)
		if err != nil {
			return "", err
		}
		payload = string(raw)
	}
	// Les SDK envoient l'entrée sous forme de chaîne JSON ; la sortie revient dans « payload ».
	body, _ := json.Marshal(payload)
	start := time.Now()
	data, err := c.post(ctx, "/v2/rpc/"+id, body, func(req *http.Request) {
		req.Header.Set("Authorization", "Bearer "+s.token)
	})
	if err == nil {
		code, err = decodeRPC(data, out)
	}
	c.record(ctx, id, outcome(err, code), time.Since(start))
	return code, err
}

// record note l'appel, sauf s'il a été interrompu par l'arrêt du test : ce n'est pas une
// erreur du serveur.
func (c *Client) record(ctx context.Context, op, code string, elapsed time.Duration) {
	if ctx.Err() == nil {
		c.Recorder.Record(op, code, elapsed)
	}
}

// decodeRPC lit la réponse d'un RPC : une erreur du contrat arrive avec le statut 200
// dans { "error": { "code": ... } } (docs/rpc.md, « Erreurs »).
func decodeRPC(data []byte, out any) (string, error) {
	var wrapped struct {
		Payload string `json:"payload"`
	}
	if err := json.Unmarshal(data, &wrapped); err != nil {
		return "", fmt.Errorf("réponse illisible : %w", err)
	}
	var failure struct {
		Error *struct {
			Code string `json:"code"`
		} `json:"error"`
	}
	if err := json.Unmarshal([]byte(wrapped.Payload), &failure); err != nil {
		return "", fmt.Errorf("sortie illisible : %w", err)
	}
	if failure.Error != nil {
		if failure.Error.Code == "" {
			return "", errors.New("erreur sans code")
		}
		return failure.Error.Code, nil
	}
	if out != nil {
		if err := json.Unmarshal([]byte(wrapped.Payload), out); err != nil {
			return "", fmt.Errorf("sortie illisible : %w", err)
		}
	}
	return "", nil
}

// post envoie une requête JSON et rend le corps d'une réponse 200 ; tout autre statut
// est une erreur qui le nomme.
func (c *Client) post(ctx context.Context, path string, body []byte, auth func(*http.Request)) ([]byte, error) {
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, c.BaseURL+path, bytes.NewReader(body))
	if err != nil {
		return nil, err
	}
	req.Header.Set("Content-Type", "application/json")
	auth(req)
	resp, err := c.HTTP.Do(req)
	if err != nil {
		return nil, err
	}
	defer func() { _ = resp.Body.Close() }()
	data, err := io.ReadAll(resp.Body)
	if err != nil {
		return nil, err
	}
	if resp.StatusCode != http.StatusOK {
		return nil, &statusError{resp.StatusCode}
	}
	return data, nil
}

type statusError struct{ status int }

func (e *statusError) Error() string { return fmt.Sprintf("HTTP %d", e.status) }

// outcome rend le code enregistré pour un appel : HTTP_<statut> pour un statut d'échec,
// codeTransport pour une autre erreur, sinon le code du contrat ou codeOK.
func outcome(err error, code string) string {
	var status *statusError
	switch {
	case errors.As(err, &status):
		return fmt.Sprintf("HTTP_%d", status.status)
	case err != nil:
		return codeTransport
	case code != "":
		return code
	}
	return codeOK
}
