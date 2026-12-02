package loadtest

import (
	"bytes"
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"strings"
	"time"
)

// Comportement réseau du client du jeu (client/Assets/Game/Net : RpcBackend et
// NakamaRpcTransport, SDK Nakama .NET 3.23.0), reproduit pour que la charge ait la forme
// de celle des vrais joueurs.
const (
	// refreshAhead : le SDK rafraîchit la session quand elle expire dans moins de 5 min
	// (Client.DefaultExpiredTimeSpan, avec AutoRefreshSession).
	refreshAhead = 5 * time.Minute
	// maxRetries et retryDelay : RpcBackendOptions.MaxRetries et RetryDelay, pour un RPC
	// idempotent après une panne (réseau, délai, HTTP 5xx).
	maxRetries = 1
	retryDelay = 300 * time.Millisecond
)

// notIdempotent sont les RPC que RpcBackend ne retente jamais.
var notIdempotent = map[string]bool{"rpc_create_squad": true, "rpc_join_squad": true}

// Client parle à Nakama par son API HTTP, comme le SDK Unity : authentification par
// identifiant d'appareil, puis RPC avec la session du joueur (docs/rpc.md). Il ne
// dépend d'aucune bibliothèque cliente : Nakama n'a pas de client Go officiel
// (docs/versions.md, « Points à trancher », n° 9).
type Client struct {
	BaseURL   string
	ServerKey string
	HTTP      *http.Client
	Recorder  *Recorder
	// RetryDelay : pause entre deux tentatives d'un RPC idempotent ; 0 : retryDelay.
	RetryDelay time.Duration
	// Now rend l'heure, pour l'échéance des sessions ; nil : time.Now.
	Now func() time.Time
}

// Session est un joueur authentifié : ses jetons, l'échéance du jeton de session, et
// l'appareil qui permet de se réauthentifier quand le jeton de rafraîchissement ne vaut plus.
type Session struct {
	device  string
	token   string
	refresh string
	expires time.Time
}

func (c *Client) now() time.Time {
	if c.Now != nil {
		return c.Now()
	}
	return time.Now()
}

// Authenticate crée ou retrouve le compte de l'appareil deviceID (opération
// « authenticate »).
func (c *Client) Authenticate(ctx context.Context, deviceID string) (*Session, error) {
	s := &Session{device: deviceID}
	body, _ := json.Marshal(map[string]string{"id": deviceID})
	if err := c.openSession(ctx, s, "authenticate", "/v2/account/authenticate/device?create=true", body); err != nil {
		return nil, err
	}
	return s, nil
}

// renew renouvelle la session par son jeton de rafraîchissement (opération
// « session_refresh » : route SessionRefresh de Nakama 3.42.0, apigrpc.proto, POST
// /v2/account/session/refresh, clé serveur en authentification basique, corps
// { "token": <jeton de rafraîchissement> }). S'il est refusé (échu, révoqué), le joueur se
// réauthentifie par son appareil, comme NakamaRpcTransport.SignIn.
func (c *Client) renew(ctx context.Context, s *Session) error {
	if s.refresh != "" {
		body, _ := json.Marshal(map[string]string{"token": s.refresh})
		err := c.openSession(ctx, s, "session_refresh", "/v2/account/session/refresh", body)
		var status *statusError
		if err == nil || !errors.As(err, &status) || status.status != http.StatusUnauthorized {
			return err
		}
	}
	fresh, err := c.Authenticate(ctx, s.device)
	if err != nil {
		return err
	}
	*s = *fresh
	return nil
}

// openSession appelle une route qui rend une session (authentification ou
// rafraîchissement) et met s à jour.
func (c *Client) openSession(ctx context.Context, s *Session, op, path string, body []byte) error {
	start := time.Now()
	data, err := c.post(ctx, path, body, func(req *http.Request) {
		req.SetBasicAuth(c.ServerKey, "")
	})
	var out struct {
		Token        string `json:"token"`
		RefreshToken string `json:"refresh_token"`
	}
	var expires time.Time
	if err == nil {
		if err = json.Unmarshal(data, &out); err == nil {
			expires, err = tokenExpiry(out.Token)
		}
	}
	c.record(ctx, op, outcome(err, ""), time.Since(start))
	if err != nil {
		return err
	}
	s.token, s.expires = out.Token, expires
	if out.RefreshToken != "" {
		s.refresh = out.RefreshToken
	}
	return nil
}

// tokenExpiry lit l'échéance (« exp ») d'un jeton de session de Nakama, un JWT, comme
// Session.Restore du SDK : le jeton est décodé, pas vérifié.
func tokenExpiry(token string) (time.Time, error) {
	parts := strings.Split(token, ".")
	if len(parts) != 3 {
		return time.Time{}, errors.New("jeton de session : pas un JWT")
	}
	raw, err := base64.RawURLEncoding.DecodeString(parts[1])
	var claims struct {
		Exp int64 `json:"exp"`
	}
	if err == nil {
		err = json.Unmarshal(raw, &claims)
	}
	if err != nil {
		return time.Time{}, fmt.Errorf("jeton de session illisible : %w", err)
	}
	if claims.Exp == 0 {
		return time.Time{}, errors.New("jeton de session sans échéance")
	}
	return time.Unix(claims.Exp, 0), nil
}

// RPC appelle le RPC id avec l'entrée in (sérialisée en JSON, nil pour une entrée vide)
// et décode sa sortie dans out (peut être nil). Rend le code d'erreur du contrat, vide
// en cas de succès ; err n'est non nil que pour un échec de transport. Comme le client du
// jeu : la session est rafraîchie si elle expire dans moins de refreshAhead ; un HTTP 401
// renouvelle la session puis refait l'appel, une fois ; une panne (réseau, HTTP 5xx) est
// retentée maxRetries fois après RetryDelay pour un RPC idempotent. Chaque tentative est
// enregistrée : le rapport compte ce que le serveur a vraiment reçu.
func (c *Client) RPC(ctx context.Context, s *Session, id string, in, out any) (string, error) {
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
	if s.expires.Sub(c.now()) < refreshAhead {
		if err := c.renew(ctx, s); err != nil {
			return "", err
		}
	}
	retries, renewed := 0, false
	for {
		start := time.Now()
		code := ""
		data, err := c.post(ctx, "/v2/rpc/"+id, body, func(req *http.Request) {
			req.Header.Set("Authorization", "Bearer "+s.token)
		})
		if err == nil {
			code, err = decodeRPC(data, out)
		}
		c.record(ctx, id, outcome(err, code), time.Since(start))
		var status *statusError
		switch {
		case err == nil || ctx.Err() != nil:
			return code, err
		case errors.As(err, &status) && status.status == http.StatusUnauthorized && !renewed:
			// Un 401 n'a pas exécuté le RPC : nouvelle session, puis le même appel.
			renewed = true
			if err := c.renew(ctx, s); err != nil {
				return "", err
			}
		case retryable(err) && !notIdempotent[id] && retries < maxRetries:
			retries++
			if !sleep(ctx, c.retryDelay()) {
				return "", ctx.Err()
			}
		default:
			return code, err
		}
	}
}

func (c *Client) retryDelay() time.Duration {
	if c.RetryDelay > 0 {
		return c.RetryDelay
	}
	return retryDelay
}

// retryable : panne que RpcBackend retente (BackendErrorCode.Offline), soit pas de
// réponse (réseau, délai), soit HTTP 5xx. Une réponse illisible ou un autre statut, non.
func retryable(err error) bool {
	var status *statusError
	if errors.As(err, &status) {
		return status.status >= http.StatusInternalServerError
	}
	var transport *transportError
	return errors.As(err, &transport)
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
// est une erreur qui le nomme, une absence de réponse une transportError.
func (c *Client) post(ctx context.Context, path string, body []byte, auth func(*http.Request)) ([]byte, error) {
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, c.BaseURL+path, bytes.NewReader(body))
	if err != nil {
		return nil, err
	}
	req.Header.Set("Content-Type", "application/json")
	auth(req)
	resp, err := c.HTTP.Do(req)
	if err != nil {
		return nil, &transportError{err}
	}
	defer func() { _ = resp.Body.Close() }()
	data, err := io.ReadAll(resp.Body)
	if err != nil {
		return nil, &transportError{err}
	}
	if resp.StatusCode != http.StatusOK {
		return nil, &statusError{resp.StatusCode}
	}
	return data, nil
}

type statusError struct{ status int }

func (e *statusError) Error() string { return fmt.Sprintf("HTTP %d", e.status) }

// transportError : la requête n'a pas reçu de réponse complète (réseau, délai dépassé).
type transportError struct{ err error }

func (e *transportError) Error() string { return e.err.Error() }
func (e *transportError) Unwrap() error { return e.err }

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
