package rpc

import (
	"context"
	"encoding/json"
	"errors"
	"strings"
	"testing"
)

type echoInput struct {
	Name string `json:"name"`
}

// echo rend l'entrée décodée et le joueur, pour observer ce que reçoit un handler.
func echo(_ context.Context, userID string, payload []byte) (any, error) {
	var in echoInput
	if err := Decode(payload, &in); err != nil {
		return nil, err
	}
	return map[string]string{"user": userID, "name": in.Name}, nil
}

// errorCode extrait le code d'un corps { "error": { "code", "message" } }.
func errorCode(t *testing.T, body string) Code {
	t.Helper()
	var envelope struct {
		Error *Error `json:"error"`
	}
	if err := json.Unmarshal([]byte(body), &envelope); err != nil || envelope.Error == nil {
		t.Fatalf("corps %q : pas une enveloppe d'erreur (%v)", body, err)
	}
	if envelope.Error.Message == "" {
		t.Errorf("corps %q : message vide", body)
	}
	return envelope.Error.Code
}

func TestCallSuccess(t *testing.T) {
	cases := map[string]string{
		`{"name":"a"}`:                      `{"api_version":"1.0","name":"a","user":"u1"}`,
		``:                                  `{"api_version":"1.0","name":"","user":"u1"}`,
		"  {}\n":                            `{"api_version":"1.0","name":"","user":"u1"}`,
		`{"name":"a","inconnu":[1,2]}`:      `{"api_version":"1.0","name":"a","user":"u1"}`,
		`{"api_version":"1.0","name":"a"}`:  `{"api_version":"1.0","name":"a","user":"u1"}`,
		`{"api_version":"1.7","name":"a"}`:  `{"api_version":"1.0","name":"a","user":"u1"}`,
		`{"api_version":"1","name":"a"}`:    `{"api_version":"1.0","name":"a","user":"u1"}`,
		`{"api_version":null,"name":"été"}`: `{"api_version":"1.0","name":"été","user":"u1"}`,
	}
	for payload, want := range cases {
		got, err := Call(context.Background(), echo, "u1", payload)
		if err != nil || got != want {
			t.Errorf("Call(%q) = %q, %v ; attendu %q", payload, got, err, want)
		}
	}
}

func TestCallEmptyResults(t *testing.T) {
	for _, result := range []any{nil, struct{}{}, map[string]int{}} {
		h := func(context.Context, string, []byte) (any, error) { return result, nil }
		got, err := Call(context.Background(), h, "u1", "{}")
		if err != nil || got != `{"api_version":"1.0"}` {
			t.Errorf("résultat %#v : %q, %v", result, got, err)
		}
	}
}

func TestCallContractErrors(t *testing.T) {
	cases := []struct {
		label, userID, payload string
		want                   Code
	}{
		{"sans session", "", `{}`, Unauthenticated},
		{"sans session, entrée invalide", "", `{`, Unauthenticated},
		{"majeur supérieur", "u1", `{"api_version":"2.0"}`, VersionMismatch},
		{"majeur inférieur", "u1", `{"api_version":"0.9"}`, VersionMismatch},
		{"version vide", "u1", `{"api_version":""}`, InvalidArgument},
		{"version non numérique", "u1", `{"api_version":"v1.0"}`, InvalidArgument},
		{"version de mauvais type", "u1", `{"api_version":1}`, InvalidArgument},
		{"JSON tronqué", "u1", `{"name":`, InvalidArgument},
		{"tableau", "u1", `[]`, InvalidArgument},
		{"null", "u1", `null`, InvalidArgument},
		{"chaîne", "u1", `"abc"`, InvalidArgument},
		{"texte", "u1", `bonjour`, InvalidArgument},
		{"champ de mauvais type", "u1", `{"name":12}`, InvalidArgument},
	}
	for _, tc := range cases {
		t.Run(tc.label, func(t *testing.T) {
			body, err := Call(context.Background(), echo, tc.userID, tc.payload)
			if err != nil {
				t.Fatalf("erreur interne inattendue : %v", err)
			}
			if got := errorCode(t, body); got != tc.want {
				t.Errorf("code %s, attendu %s (corps %s)", got, tc.want, body)
			}
			if strings.Contains(body, "api_version\":\"1.0") {
				t.Errorf("une erreur ne porte pas la version : %s", body)
			}
		})
	}
}

func TestCallHandlerErrors(t *testing.T) {
	wrapped := func(context.Context, string, []byte) (any, error) {
		return nil, errors.Join(errors.New("contexte"), Errorf(NotFound, "rencontre %d inconnue", 7))
	}
	body, err := Call(context.Background(), wrapped, "u1", "{}")
	if err != nil || body != `{"error":{"code":"NOT_FOUND","message":"rencontre 7 inconnue"}}` {
		t.Errorf("erreur du contrat : %q, %v", body, err)
	}

	boom := errors.New("base injoignable")
	internal := func(context.Context, string, []byte) (any, error) { return nil, boom }
	if body, err := Call(context.Background(), internal, "u1", "{}"); !errors.Is(err, boom) || body != "" {
		t.Errorf("panne interne : %q, %v ; attendu un corps vide et l'erreur d'origine", body, err)
	}

	for _, result := range []any{[]int{1}, "texte", make(chan int)} {
		h := func(context.Context, string, []byte) (any, error) { return result, nil }
		if body, err := Call(context.Background(), h, "u1", "{}"); err == nil {
			t.Errorf("résultat %T accepté : %q", result, body)
		}
	}
}

func TestErrorString(t *testing.T) {
	if got := Errorf(SquadFull, "4 joueurs").Error(); got != "SQUAD_FULL: 4 joueurs" {
		t.Errorf("Error() = %q", got)
	}
	codes := []Code{Unauthenticated, InvalidArgument, NotFound, AlreadyCompleted, Expired,
		RateLimited, Implausible, VersionMismatch, SquadFull}
	seen := map[Code]bool{}
	for _, code := range codes {
		if seen[code] || string(code) != strings.ToUpper(string(code)) {
			t.Errorf("code %q en double ou mal écrit", code)
		}
		seen[code] = true
	}
}
