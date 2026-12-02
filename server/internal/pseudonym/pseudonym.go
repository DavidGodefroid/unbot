// Package pseudonym filtre le pseudonyme choisi par le joueur (docs/spec.md, section 6,
// « Comptes » : « filtré contre une liste de termes interdits »). Tout se fait ici, sans
// service tiers : longueur, caractères admis, puis liste de termes (banned.txt).
package pseudonym

import (
	_ "embed"
	"errors"
	"slices"
	"strings"
	"unicode"
	"unicode/utf8"

	"golang.org/x/text/unicode/norm"
)

// Bornes du pseudonyme, en caractères (points de code après normalisation NFC).
const (
	MinLength = 3
	MaxLength = 20
)

// Raisons de refus, rendues telles quelles au client dans le message d'erreur de Nakama.
var (
	ErrLength     = errors.New("PSEUDONYM_LENGTH")
	ErrCharacters = errors.New("PSEUDONYM_CHARACTERS")
	ErrForbidden  = errors.New("PSEUDONYM_FORBIDDEN")
)

// separators sont les caractères admis en plus des lettres latines et des chiffres. Ils
// ne comptent pas dans la comparaison avec la liste : « c.o.n.n.a.r.d » est reconnu.
const separators = " -_.'"

//go:embed banned.txt
var bannedList string

// Portée d'une entrée de la liste (préfixe de la ligne, voir banned.txt).
const (
	anywhere = iota // sans préfixe : partout, lettres répétées réduites
	whole           // « = » : mot entier, ou pseudonyme entier sans séparateurs
	exact           // « ! » : partout, lettres doublées gardées
)

// term est une entrée de la liste, déjà passée par fold (et squeeze, sauf « exact »).
type term struct {
	text  string
	scope int
}

var banned = parseList(bannedList)

func parseList(list string) []term {
	var out []term
	for _, line := range strings.Split(list, "\n") {
		line = strings.TrimSpace(line)
		if line == "" || strings.HasPrefix(line, "#") {
			continue
		}
		t := term{text: line, scope: anywhere}
		if rest, ok := strings.CutPrefix(line, "="); ok {
			t = term{text: rest, scope: whole}
		} else if rest, ok := strings.CutPrefix(line, "!"); ok {
			t = term{text: rest, scope: exact}
		}
		if t.text = fold(t.text); t.scope != exact {
			t.text = squeeze(t.text)
		}
		out = append(out, t)
	}
	return out
}

// Check rend le pseudonyme tel qu'il sera enregistré, ou la raison du refus. Les espaces
// en tête et en fin sont retirés, ceux de l'intérieur réduits à un seul, et le texte est
// normalisé en NFC. Vide après cela : le joueur retire son pseudonyme, c'est admis (le nom
// d'utilisateur généré s'affiche alors, docs/rpc.md).
func Check(name string) (string, error) {
	if !utf8.ValidString(name) {
		return "", ErrCharacters
	}
	name = strings.Join(strings.Fields(norm.NFC.String(name)), " ")
	if name == "" {
		return "", nil
	}
	if n := utf8.RuneCountInString(name); n < MinLength || n > MaxLength {
		return "", ErrLength
	}
	letters := 0
	for _, r := range name {
		switch {
		case unicode.IsLetter(r) && unicode.Is(unicode.Latin, r):
			letters++
		case r >= '0' && r <= '9', strings.ContainsRune(separators, r):
		default:
			return "", ErrCharacters
		}
	}
	if letters == 0 {
		return "", ErrCharacters
	}
	if forbidden(name) {
		return "", ErrForbidden
	}
	return name, nil
}

// forbidden compare le pseudonyme à la liste, sans casse, sans accents, chiffres lus comme
// les lettres qu'ils imitent, séparateurs retirés et lettres répétées réduites à une.
func forbidden(name string) bool {
	words := strings.FieldsFunc(fold(name), func(r rune) bool { return strings.ContainsRune(separators, r) })
	raw := strings.Join(words, "")
	compact := squeeze(raw)
	for i, w := range words {
		words[i] = squeeze(w)
	}
	for _, t := range banned {
		switch t.scope {
		case exact:
			if strings.Contains(raw, t.text) {
				return true
			}
		case anywhere:
			if strings.Contains(compact, t.text) {
				return true
			}
		case whole:
			if compact == t.text || slices.Contains(words, t.text) {
				return true
			}
		}
	}
	return false
}

// leet lit les chiffres comme les lettres qu'ils imitent le plus souvent.
var leet = strings.NewReplacer("0", "o", "1", "i", "3", "e", "4", "a", "5", "s", "7", "t", "8", "b")

// fold met en minuscules, retire les accents (décomposition NFD, marques combinantes
// supprimées) et lit les chiffres comme des lettres. Les ligatures œ et æ deviennent oe et ae.
func fold(s string) string {
	var b strings.Builder
	for _, r := range norm.NFD.String(strings.ToLower(s)) {
		switch {
		case unicode.Is(unicode.Mn, r):
		case r == 'œ':
			b.WriteString("oe")
		case r == 'æ':
			b.WriteString("ae")
		case r == 'ß':
			b.WriteString("ss")
		default:
			b.WriteRune(r)
		}
	}
	return leet.Replace(b.String())
}

// squeeze réduit chaque suite d'une même lettre à une seule : « fuuuck » devient « fuck ».
func squeeze(s string) string {
	var b strings.Builder
	var last rune = -1
	for _, r := range s {
		if r != last {
			b.WriteRune(r)
		}
		last = r
	}
	return b.String()
}
