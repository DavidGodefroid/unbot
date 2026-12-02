package module

import (
	"fmt"
	"strings"
)

// Variables d'environnement du sel de la menace (ADR 0013, point 2), lues par Getenv :
// --runtime.env de Nakama, puis l'environnement du processus.
const (
	// EnvMode vaut « development » sur une machine de développement (docker compose
	// local, tests d'intégration) ; toute autre valeur, et son absence, valent hors
	// développement (staging, production).
	EnvMode = "UNBOT_ENV"
	// EnvThreatSalt est le sel secret de la menace : hash(sel, cellule, période).
	EnvThreatSalt = "UNBOT_THREAT_SALT"
)

// developmentMode est la valeur de EnvMode sur une machine de développement.
const developmentMode = "development"

// DevThreatSalt est la valeur de développement du sel, publique (server/.env.example,
// server/docker-compose.yml) : refusée hors développement, comme toute valeur « dev-only-... ».
const DevThreatSalt = "dev-only-threat-salt"

// minSaltLength est la longueur minimale du sel hors développement, en octets : 32
// caractères hexadécimaux (openssl rand -hex 16) ou plus.
const minSaltLength = 32

// threatSalt rend le sel de la menace. En développement, son absence vaut DevThreatSalt.
// Hors développement, le module refuse de démarrer sans sel, avec une valeur de
// développement ou avec un sel trop court : la menace de chaque cellule se calculerait
// sans secret et redésignerait la cellule d'une rencontre (ADR 0013).
func threatSalt(getenv func(string) string) (string, error) {
	salt := getenv(EnvThreatSalt)
	if getenv(EnvMode) == developmentMode {
		if salt == "" {
			salt = DevThreatSalt
		}
		return salt, nil
	}
	switch {
	case salt == "":
		return "", fmt.Errorf("%s absent : obligatoire hors développement (%s=%s sur une machine de développement)", EnvThreatSalt, EnvMode, developmentMode)
	case strings.HasPrefix(salt, "dev-only-"):
		return "", fmt.Errorf("%s vaut une valeur de développement, publique : refusée hors développement", EnvThreatSalt)
	case len(salt) < minSaltLength:
		return "", fmt.Errorf("%s trop court : %d octets au moins hors développement", EnvThreatSalt, minSaltLength)
	}
	return salt, nil
}
