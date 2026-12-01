// Package rpc porte l'enveloppe commune des RPC d'Unbot (docs/rpc.md) : version d'API,
// contrôle de session, décodage de l'entrée et format des erreurs. Il ne dépend pas de Nakama.
package rpc

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"reflect"
	"strconv"
	"strings"
)

// APIVersion est la version courante du contrat, « MAJEUR.MINEUR ».
const APIVersion = "1.0"

// Code est un code d'erreur de docs/rpc.md.
type Code string

// Codes d'erreur du contrat.
const (
	Unauthenticated  Code = "UNAUTHENTICATED"
	InvalidArgument  Code = "INVALID_ARGUMENT"
	NotFound         Code = "NOT_FOUND"
	AlreadyCompleted Code = "ALREADY_COMPLETED"
	Expired          Code = "EXPIRED"
	RateLimited      Code = "RATE_LIMITED"
	Implausible      Code = "IMPLAUSIBLE"
	VersionMismatch  Code = "VERSION_MISMATCH"
	SquadFull        Code = "SQUAD_FULL"
)

// Error est une erreur du contrat, renvoyée au client dans le corps de la réponse.
// Message est destiné aux journaux, pas à l'affichage.
type Error struct {
	Code    Code   `json:"code"`
	Message string `json:"message"`
}

func (e *Error) Error() string { return string(e.Code) + ": " + e.Message }

// Errorf construit une erreur du contrat.
func Errorf(code Code, format string, args ...any) *Error {
	return &Error{Code: code, Message: fmt.Sprintf(format, args...)}
}

// Handler traite un RPC pour un joueur authentifié. payload est toujours un objet JSON.
// Le résultat doit se sérialiser en objet JSON ; une *Error part telle quelle au client,
// toute autre erreur est une panne interne.
type Handler func(ctx context.Context, userID string, payload []byte) (any, error)

// Decode lit l'entrée d'un RPC dans v, pointeur vers une structure dont les champs portent
// une étiquette json. Les noms de champs sont sensibles à la casse (« CELL » n'est pas
// « cell »), contrairement au décodage par défaut de encoding/json ; un champ inconnu est
// ignoré, un champ de mauvais type donne INVALID_ARGUMENT. Seul le premier niveau est
// filtré : une entrée à objets imbriqués devra filtrer chaque niveau de la même façon.
func Decode(payload []byte, v any) error {
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(payload, &fields); err != nil {
		return Errorf(InvalidArgument, "entrée mal formée : %v", err)
	}
	exact := make(map[string]json.RawMessage, len(fields))
	target := reflect.TypeOf(v).Elem()
	for i := range target.NumField() {
		name, _, _ := strings.Cut(target.Field(i).Tag.Get("json"), ",")
		if raw, found := fields[name]; found {
			exact[name] = raw
		}
	}
	data, err := json.Marshal(exact)
	if err == nil {
		err = json.Unmarshal(data, v)
	}
	if err != nil {
		return Errorf(InvalidArgument, "entrée mal formée : %v", err)
	}
	return nil
}

// Call applique l'enveloppe commune puis appelle h. Le corps rendu est soit la réponse
// avec « api_version », soit { "error": { "code", "message" } }. L'erreur rendue n'est
// non nulle que pour une panne interne, qui n'a pas de code dans le contrat.
func Call(ctx context.Context, h Handler, userID, payload string) (string, error) {
	result, err := call(ctx, h, userID, payload)
	var contractErr *Error
	switch {
	case errors.As(err, &contractErr):
		body, marshalErr := json.Marshal(map[string]*Error{"error": contractErr})
		return string(body), marshalErr
	case err != nil:
		return "", err
	}
	return result, nil
}

func call(ctx context.Context, h Handler, userID, payload string) (string, error) {
	if userID == "" {
		return "", Errorf(Unauthenticated, "pas de session valide")
	}
	input := bytes.TrimSpace([]byte(payload))
	if len(input) == 0 {
		input = []byte("{}")
	}
	var common struct {
		APIVersion *string `json:"api_version"`
	}
	if input[0] != '{' {
		return "", Errorf(InvalidArgument, "l'entrée doit être un objet JSON")
	}
	if err := Decode(input, &common); err != nil {
		return "", err
	}
	if common.APIVersion != nil {
		if err := checkVersion(*common.APIVersion); err != nil {
			return "", err
		}
	}
	result, err := h(ctx, userID, input)
	if err != nil {
		return "", err
	}
	body, err := json.Marshal(result)
	if err != nil {
		return "", fmt.Errorf("rpc: réponse non sérialisable : %w", err)
	}
	return withVersion(body)
}

// maxVersionInMessage borne ce qu'un message d'erreur recopie d'une version reçue.
const maxVersionInMessage = 16

// checkVersion compare, en entiers, la version majeure du client à celle du serveur.
// Une version qui n'est pas « MAJEUR.MINEUR » en chiffres donne INVALID_ARGUMENT.
func checkVersion(client string) error {
	shown := client
	if len(shown) > maxVersionInMessage {
		shown = shown[:maxVersionInMessage] + "…"
	}
	clientMajor, ok := parseVersion(client)
	if !ok {
		return Errorf(InvalidArgument, "api_version %q n'est pas de la forme MAJEUR.MINEUR", shown)
	}
	if serverMajor, _ := parseVersion(APIVersion); clientMajor != serverMajor {
		return Errorf(VersionMismatch, "version %s du client, version %s du serveur", shown, APIVersion)
	}
	return nil
}

// parseVersion rend le majeur d'une version « MAJEUR.MINEUR » faite de chiffres seuls.
func parseVersion(version string) (major uint64, ok bool) {
	majorText, minorText, found := strings.Cut(version, ".")
	major, errMajor := strconv.ParseUint(majorText, 10, 32)
	_, errMinor := strconv.ParseUint(minorText, 10, 32)
	ok = found && errMajor == nil && errMinor == nil && !strings.ContainsAny(version, "+-")
	return major, ok
}

// withVersion ajoute « api_version » en tête de l'objet JSON body.
func withVersion(body []byte) (string, error) {
	rest := bytes.TrimPrefix(body, []byte("{"))
	if bytes.Equal(body, []byte("null")) {
		rest = []byte("}")
	} else if len(rest) == len(body) {
		return "", fmt.Errorf("rpc: la réponse doit être un objet JSON, reçu %.40s", body)
	}
	prefix := `{"api_version":"` + APIVersion + `"`
	if !bytes.Equal(rest, []byte("}")) {
		prefix += ","
	}
	return prefix + string(rest), nil
}
