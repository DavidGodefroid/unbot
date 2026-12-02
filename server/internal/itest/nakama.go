//go:build integration

package itest

import (
	"bytes"
	"context"
	"encoding/base64"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"time"
)

// Clés par défaut de Nakama, valables seulement pour ce serveur jetable.
const (
	serverKey = "defaultkey"
	// HTTPKey autorise un appel de RPC de serveur à serveur, sans session de joueur.
	HTTPKey = "defaulthttpkey"
)

// Nakama est un serveur Nakama jetable qui a chargé le module d'Unbot.
type Nakama struct {
	Container string
	BaseURL   string
}

// BuildModule construit le greffon dans l'image de construction figée, comme en
// production, et rend le dossier qui contient unbot.so. Les dépendances viennent du
// cache de modules de la machine, monté en lecture seule dans le conteneur : la construction ne touche
// pas au réseau et échoue si go.mod demande une autre version de Go que celle de l'image.
func BuildModule(workDir string) (string, error) {
	modules := filepath.Join(workDir, "modules")
	if err := os.MkdirAll(modules, 0o755); err != nil {
		return "", err
	}
	modCache, err := exec.CommandContext(context.Background(), "go", "env", "GOMODCACHE").Output()
	if err != nil {
		return "", fmt.Errorf("go env GOMODCACHE : %w", err)
	}
	_, err = Docker(nil, "run", "--rm",
		"-v", ServerDir()+":/backend:ro", "-v", strings.TrimSpace(string(modCache))+":/go/pkg/mod:ro",
		"-v", modules+":/out", "-w", "/backend",
		"-e", "GOTOOLCHAIN=local", "-e", "GOPROXY=off", "-e", "GOFLAGS=-mod=readonly",
		PluginBuilderImage, "build", "-trimpath", "-buildvcs=false", "-buildmode=plugin", "-o", "/out/unbot.so", ".")
	return modules, err
}

// MigrateNakama crée ou met à jour les tables internes de Nakama, comme le service
// « nakama-migrate » de docker-compose.yml. À lancer avant les migrations du jeu.
func MigrateNakama(pg *Postgres) error {
	_, err := Docker(nil, "run", "--rm", "--network", pg.Network, "--entrypoint", "/nakama/nakama",
		NakamaImage, "migrate", "up", "--database.address", pg.InternalAddress())
	return err
}

// StartNakama lance le serveur avec le greffon de modulesDir et le dossier balance/ du
// dépôt, et attend qu'il réponde. Les migrations doivent déjà être appliquées.
func StartNakama(pg *Postgres, modulesDir string) (*Nakama, error) {
	n := &Nakama{Container: pg.Network + "-nakama"}
	node, err := ComposeNodeName()
	if err != nil {
		return nil, err
	}
	balanceDir := filepath.Join(ServerDir(), "..", "balance")
	// Mode et sel de la menace de docker-compose.yml (développement, ADR 0013), lus par le
	// module dans l'environnement du processus.
	args := []string{"run", "-d", "--name", n.Container, "--network", pg.Network, "-p", "127.0.0.1::7350",
		"-v", modulesDir + ":/nakama/data/modules:ro", "-v", balanceDir + ":/nakama/data/balance:ro"}
	for _, variable := range []string{"UNBOT_ENV", "UNBOT_THREAT_SALT"} {
		value, err := ComposeDefault(variable)
		if err != nil {
			return nil, err
		}
		args = append(args, "-e", variable+"="+value)
	}
	// Réglages de docker-compose.yml : connexions à la base et durées des jetons.
	args = append(args, "--entrypoint", "/nakama/nakama", NakamaImage,
		"--name", node, "--database.address", pg.InternalAddress(),
		"--runtime.path", "/nakama/data/modules", "--logger.level", "DEBUG")
	for option, variable := range map[string]string{
		"--database.max_open_conns": "NAKAMA_DB_MAX_OPEN_CONNS", "--database.max_idle_conns": "NAKAMA_DB_MAX_IDLE_CONNS",
		"--session.token_expiry_sec": "NAKAMA_SESSION_TOKEN_EXPIRY_SEC", "--session.refresh_token_expiry_sec": "NAKAMA_REFRESH_TOKEN_EXPIRY_SEC",
		"--shutdown_grace_sec": "NAKAMA_SHUTDOWN_GRACE_SEC",
	} {
		value, err := ComposeDefault(variable)
		if err != nil {
			return nil, err
		}
		args = append(args, option, value)
	}
	if _, err := Docker(nil, args...); err != nil {
		return nil, err
	}
	return n, n.awaitHealthy()
}

// awaitHealthy relit le port publié du conteneur et attend que le serveur réponde.
func (n *Nakama) awaitHealthy() error {
	address, err := Docker(nil, "port", n.Container, "7350/tcp")
	if err != nil {
		return err
	}
	n.BaseURL = "http://" + strings.Fields(address)[0]
	healthy := func() error {
		status, data, err := n.Do(http.MethodGet, "/healthcheck", "", nil)
		return expectOK("healthcheck", status, data, err)
	}
	return WaitFor(60*time.Second, healthy)
}

// Kill arrête le serveur net (SIGKILL), comme une panne : rien de ce qui était en cours
// n'est terminé proprement. La base n'est pas touchée.
func (n *Nakama) Kill() error {
	_, err := Docker(nil, "kill", n.Container)
	return err
}

// stopTimeout est le délai entre SIGTERM et SIGKILL de « docker stop » : stop_grace_period
// de docker-compose.yml.
const stopTimeout = "30"

// Shutdown arrête le serveur comme « docker stop » : SIGTERM, délai de grâce de Nakama,
// SIGKILL au bout de stopTimeout secondes. La base n'est pas touchée.
func (n *Nakama) Shutdown() error {
	_, err := Docker(nil, "stop", "-t", stopTimeout, n.Container)
	return err
}

// Restart relance le serveur arrêté par Kill ou Shutdown, avec le même greffon et la même base, et
// attend qu'il réponde. Son port a pu changer : BaseURL est mis à jour. Les sessions
// ouvertes avant l'arrêt sont à rouvrir.
func (n *Nakama) Restart() error {
	if _, err := Docker(nil, "start", n.Container); err != nil {
		return err
	}
	return n.awaitHealthy()
}

// Stop supprime le conteneur.
func (n *Nakama) Stop() { _, _ = Docker(nil, "rm", "-f", "-v", n.Container) }

// Logs rend le journal du serveur.
func (n *Nakama) Logs() string {
	ctx, cancel := context.WithTimeout(context.Background(), time.Minute)
	defer cancel()
	out, _ := exec.CommandContext(ctx, "docker", "logs", n.Container).CombinedOutput()
	return string(out)
}

// Do envoie une requête HTTP à Nakama. authorization remplit l'en-tête du même nom ;
// body, s'il n'est pas nil, est envoyé en JSON.
func (n *Nakama) Do(method, path, authorization string, body any) (int, []byte, error) {
	var reader io.Reader
	if body != nil {
		data, err := json.Marshal(body)
		if err != nil {
			return 0, nil, err
		}
		reader = bytes.NewReader(data)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, method, n.BaseURL+path, reader)
	if err != nil {
		return 0, nil, err
	}
	req.Header.Set("Content-Type", "application/json")
	if authorization != "" {
		req.Header.Set("Authorization", authorization)
	}
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		return 0, nil, err
	}
	defer func() { _ = resp.Body.Close() }()
	data, err := io.ReadAll(resp.Body)
	return resp.StatusCode, data, err
}

// Session est un joueur connecté.
type Session struct {
	UserID, Username string
	bearer           string
}

// Authenticate crée un compte anonyme par identifiant d'appareil, comme le client au
// premier lancement, et rend sa session.
func (n *Nakama) Authenticate(deviceID string) (*Session, error) {
	basic := "Basic " + base64.StdEncoding.EncodeToString([]byte(serverKey+":"))
	status, data, err := n.Do(http.MethodPost, "/v2/account/authenticate/device?create=true", basic, map[string]string{"id": deviceID})
	var auth struct {
		Token string `json:"token"`
	}
	if err := expectOK("authentification", status, data, err); err != nil {
		return nil, err
	}
	if err := json.Unmarshal(data, &auth); err != nil || auth.Token == "" {
		return nil, fmt.Errorf("authentification : pas de jeton dans %s", data)
	}
	s := &Session{bearer: "Bearer " + auth.Token}
	status, data, err = n.Do(http.MethodGet, "/v2/account", s.bearer, nil)
	var account struct {
		User struct {
			ID       string `json:"id"`
			Username string `json:"username"`
		} `json:"user"`
	}
	if err := expectOK("lecture du compte", status, data, err); err != nil {
		return nil, err
	}
	if err := json.Unmarshal(data, &account); err != nil || account.User.ID == "" {
		return nil, fmt.Errorf("lecture du compte : pas d'identifiant dans %s", data)
	}
	s.UserID, s.Username = account.User.ID, account.User.Username
	return s, nil
}

// DeleteAccount supprime le compte du joueur par l'API client de Nakama, comme le fait le
// client depuis ses réglages (docs/rpc.md, « Suppression du compte »).
func (n *Nakama) DeleteAccount(session *Session) error {
	status, data, err := n.Do(http.MethodDelete, "/v2/account", session.bearer, nil)
	return expectOK("suppression du compte", status, data, err)
}

// RPC appelle un RPC comme le font les SDK Nakama : l'entrée JSON est envoyée sous forme
// de chaîne JSON, la sortie revient dans le champ « payload ». session nil : appel par
// clé HTTP, sans joueur. Rend le statut HTTP et le corps produit par le module.
func (n *Nakama) RPC(session *Session, id, payload string) (int, string, error) {
	path, authorization := "/v2/rpc/"+id, ""
	if session != nil {
		authorization = session.bearer
	} else {
		path += "?http_key=" + HTTPKey
	}
	var body any
	if payload != "" {
		body = payload
	}
	status, data, err := n.Do(http.MethodPost, path, authorization, body)
	if err != nil || status != http.StatusOK {
		return status, string(data), err
	}
	var wrapped struct {
		Payload string `json:"payload"`
	}
	err = json.Unmarshal(data, &wrapped)
	return status, wrapped.Payload, err
}

// expectOK rend une erreur si la requête a échoué ou n'a pas répondu 200.
func expectOK(what string, status int, data []byte, err error) error {
	if err != nil {
		return fmt.Errorf("%s : %w", what, err)
	}
	if status != http.StatusOK {
		return fmt.Errorf("%s : statut %d, %s", what, status, data)
	}
	return nil
}
