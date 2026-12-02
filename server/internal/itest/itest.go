//go:build integration

// Package itest fournit le harnais des tests d'intégration : PostgreSQL et Nakama en
// conteneurs, pilotés par la commande docker, aux versions figées par docs/versions.md.
// Lancement : UNBOT_INTEGRATION=1 tools/check.sh server.
package itest

import (
	"bytes"
	"context"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"runtime"
	"strings"
	"time"
)

// Images figées par docs/versions.md.
const (
	PostgresImage      = "postgres:16.16-bookworm"
	NakamaImage        = "heroiclabs/nakama:3.42.0"
	PluginBuilderImage = "heroiclabs/nakama-pluginbuilder:3.42.0"
)

// Identifiants de la base jetable des tests, sans valeur hors de ces conteneurs.
const (
	dbUser     = "postgres"
	dbPassword = "itest"
	dbName     = "nakama"
)

// Enabled dit si les tests d'intégration sont demandés (UNBOT_INTEGRATION=1).
func Enabled() bool { return os.Getenv("UNBOT_INTEGRATION") == "1" }

// ServerDir rend le dossier server/ du dépôt.
func ServerDir() string {
	_, file, _, _ := runtime.Caller(0)
	return filepath.Join(filepath.Dir(file), "..", "..")
}

// ComposeDefault rend la valeur par défaut d'une variable de server/docker-compose.yml,
// écrite « ${NOM:-valeur} » : le harnais règle ses conteneurs comme l'environnement local.
func ComposeDefault(name string) (string, error) {
	compose, err := os.ReadFile(filepath.Join(ServerDir(), "docker-compose.yml"))
	if err != nil {
		return "", err
	}
	match := regexp.MustCompile(`\$\{` + regexp.QuoteMeta(name) + `:-([^}]*)\}`).FindSubmatch(compose)
	if match == nil {
		return "", fmt.Errorf("docker-compose.yml : pas de valeur par défaut pour %s", name)
	}
	return string(match[1]), nil
}

// ComposeNodeName rend le nom de nœud Nakama de server/docker-compose.yml (option --name) :
// il fait partie de chaque identifiant de match, donc de chaque message (ADR 0010, point 9).
func ComposeNodeName() (string, error) {
	compose, err := os.ReadFile(filepath.Join(ServerDir(), "docker-compose.yml"))
	if err != nil {
		return "", err
	}
	match := regexp.MustCompile(`--name (\S+)`).FindSubmatch(compose)
	if match == nil {
		return "", fmt.Errorf("docker-compose.yml : pas d'option --name pour Nakama")
	}
	return string(match[1]), nil
}

// Docker lance « docker args... » et rend sa sortie standard. L'erreur porte la sortie
// d'erreur de la commande.
func Docker(stdin io.Reader, args ...string) (string, error) {
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Minute)
	defer cancel()
	var stdout, stderr bytes.Buffer
	cmd := exec.CommandContext(ctx, "docker", args...)
	cmd.Stdin, cmd.Stdout, cmd.Stderr = stdin, &stdout, &stderr
	if err := cmd.Run(); err != nil {
		return stdout.String(), fmt.Errorf("docker %s : %w\n%s", strings.Join(args, " "), err, stderr.String())
	}
	return strings.TrimSpace(stdout.String()), nil
}

// WaitFor rappelle check chaque demi-seconde jusqu'à ce qu'il réussisse ou que timeout
// soit écoulé ; il rend alors la dernière erreur.
func WaitFor(timeout time.Duration, check func() error) error {
	deadline := time.Now().Add(timeout)
	for {
		err := check()
		if err == nil || time.Now().After(deadline) {
			return err
		}
		time.Sleep(500 * time.Millisecond)
	}
}

// Postgres est un PostgreSQL jetable dans son propre réseau Docker.
type Postgres struct {
	Network   string // réseau Docker où le conteneur s'appelle Container
	Container string
	HostDSN   string // adresse vue de la machine qui lance les tests
}

// InternalAddress rend l'adresse de la base vue du réseau Docker, au format attendu par
// l'option --database.address de Nakama.
func (p *Postgres) InternalAddress() string {
	return fmt.Sprintf("%s:%s@%s:5432/%s", dbUser, dbPassword, p.Container, dbName)
}

// StartPostgres démarre PostgreSQL et attend qu'il accepte les connexions. label
// distingue les harnais lancés en parallèle. Appeler Stop à la fin.
func StartPostgres(label string) (*Postgres, error) {
	name := fmt.Sprintf("unbot-itest-%s-%d", label, os.Getpid())
	p := &Postgres{Network: name, Container: name + "-pg"}
	if _, err := Docker(nil, "network", "create", p.Network); err != nil {
		return nil, err
	}
	// Même max_connections que docker-compose.yml : rien ici ne masque une saturation que
	// l'environnement réel connaîtrait. Nakama n'en prend qu'une partie (StartNakama).
	maxConnections, err := ComposeDefault("POSTGRES_MAX_CONNECTIONS")
	if err != nil {
		p.Stop()
		return nil, err
	}
	if _, err := Docker(nil, "run", "-d", "--name", p.Container, "--network", p.Network,
		"-e", "POSTGRES_PASSWORD="+dbPassword, "-e", "POSTGRES_DB="+dbName,
		"-p", "127.0.0.1::5432", PostgresImage, "-c", "max_connections="+maxConnections); err != nil {
		p.Stop()
		return nil, err
	}
	// Par TCP : pendant l'initialisation, le serveur temporaire n'écoute que sur sa socket.
	ready := func() error {
		_, err := Docker(nil, "exec", p.Container, "pg_isready", "-h", "127.0.0.1", "-U", dbUser, "-d", dbName)
		return err
	}
	if err := WaitFor(60*time.Second, ready); err != nil {
		p.Stop()
		return nil, err
	}
	address, err := Docker(nil, "port", p.Container, "5432/tcp")
	if err != nil {
		p.Stop()
		return nil, err
	}
	p.HostDSN = fmt.Sprintf("postgres://%s:%s@%s/%s?sslmode=disable", dbUser, dbPassword, strings.Fields(address)[0], dbName)
	return p, nil
}

// Stop supprime le conteneur et son réseau.
func (p *Postgres) Stop() {
	_, _ = Docker(nil, "rm", "-f", "-v", p.Container)
	_, _ = Docker(nil, "network", "rm", p.Network)
}

// Logs rend le journal du serveur PostgreSQL (interblocages, erreurs des requêtes).
func (p *Postgres) Logs() string {
	ctx, cancel := context.WithTimeout(context.Background(), time.Minute)
	defer cancel()
	out, _ := exec.CommandContext(ctx, "docker", "logs", p.Container).CombinedOutput()
	return string(out)
}

// SQL exécute un script par psql dans le conteneur et rend sa sortie, une ligne par
// résultat, colonnes séparées par « | ».
func (p *Postgres) SQL(script string) (string, error) {
	return Docker(strings.NewReader(script), "exec", "-i", p.Container,
		"psql", "-v", "ON_ERROR_STOP=1", "-q", "-At", "-U", dbUser, "-d", dbName)
}

// ApplyMigrations applique les migrations du jeu avec server/docker/migrate.sh, le script
// du service « migrations » de docker-compose.yml, lancé de la même façon : dans l'image
// PostgreSQL, connexion par les variables de libpq. Rend la sortie du script.
func (p *Postgres) ApplyMigrations() (string, error) {
	return p.ApplyMigrationsFrom(filepath.Join(ServerDir(), "migrations"))
}

// ApplyMigrationsFrom applique de la même façon les migrations d'un autre dossier : une
// partie de celles du dépôt, pour rejouer une montée de version.
func (p *Postgres) ApplyMigrationsFrom(dir string) (string, error) {
	return Docker(nil, "run", "--rm", "--network", p.Network,
		"-e", "PGHOST="+p.Container, "-e", "PGUSER="+dbUser, "-e", "PGPASSWORD="+dbPassword, "-e", "PGDATABASE="+dbName,
		"-v", dir+":/migrations:ro",
		"-v", filepath.Join(ServerDir(), "docker", "migrate.sh")+":/usr/local/bin/unbot-migrate:ro",
		"--entrypoint", "/bin/sh", PostgresImage, "/usr/local/bin/unbot-migrate")
}
