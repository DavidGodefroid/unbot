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
	exact           // « ! » : partout, répétitions réduites à deux lettres
	reserved        // « @ » : en tête d'un mot, collé ou non à la suite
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
		} else if rest, ok := strings.CutPrefix(line, "@"); ok {
			t = term{text: rest, scope: reserved}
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
		case latinLetter(r):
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

// latinLetter dit si r est une lettre admise (ADR 0013, point 5) : a-z, A-Z, œ, æ, ß (et
// leurs majuscules Œ, Æ), ou une lettre dont la décomposition canonique (NFD) est une
// lettre ASCII suivie de marques combinantes (é, Ñ, Å…). Les formes pleine chasse, les
// petites capitales, les ligatures (ﬀ) n'ont qu'une décomposition de compatibilité, et
// ı, ſ, ł, ø, ꞥ aucune : refusées, comme toute autre écriture.
func latinLetter(r rune) bool {
	if r < utf8.RuneSelf {
		return ('a' <= r && r <= 'z') || ('A' <= r && r <= 'Z')
	}
	if strings.ContainsRune("œŒæÆß", r) {
		return true
	}
	decomposed := norm.NFD.String(string(r))
	base, size := utf8.DecodeRuneInString(decomposed)
	if size == len(decomposed) || !latinLetter(base) || base >= utf8.RuneSelf {
		return false
	}
	for _, mark := range decomposed[size:] {
		if !unicode.Is(unicode.Mn, mark) {
			return false
		}
	}
	return true
}

// wordStarts rend, pour chaque mot du pseudonyme, le reste du pseudonyme à partir de ce
// mot, passé par fold et squeeze, séparateurs retirés. Un mot commence au début, après un
// séparateur ou à une majuscule qui suit une minuscule : « TheAdmin » a deux mots.
func wordStarts(name string) []string {
	var starts []int
	var previous rune
	for i, r := range name {
		boundary := i == 0 || strings.ContainsRune(separators, previous) || (unicode.IsUpper(r) && unicode.IsLower(previous))
		if boundary && !strings.ContainsRune(separators, r) {
			starts = append(starts, i)
		}
		previous = r
	}
	out := make([]string, 0, len(starts))
	for _, start := range starts {
		rest := strings.Map(func(r rune) rune {
			if strings.ContainsRune(separators, r) {
				return -1
			}
			return r
		}, name[start:])
		out = append(out, squeeze(fold(rest)))
	}
	return out
}

// forbidden compare le pseudonyme à la liste, sans casse, sans accents, chiffres lus comme
// les lettres qu'ils imitent, séparateurs retirés et lettres répétées réduites à une (à
// deux pour les termes « ! »).
func forbidden(name string) bool {
	words := strings.FieldsFunc(fold(name), func(r rune) bool { return strings.ContainsRune(separators, r) })
	raw := strings.Join(words, "")
	compact, doubled := squeeze(raw), squeezeTo(raw, 2)
	for i, w := range words {
		words[i] = squeeze(w)
	}
	starts := wordStarts(name)
	for _, t := range banned {
		switch t.scope {
		case exact:
			if strings.Contains(doubled, t.text) {
				return true
			}
		case reserved:
			for _, rest := range starts {
				if strings.HasPrefix(rest, t.text) {
					return true
				}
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
	return squeezeTo(s, 1)
}

// squeezeTo réduit chaque suite d'une même lettre à keep lettres au plus : à deux,
// « niggger » devient « nigger » et « niger » reste « niger ».
func squeezeTo(s string, keep int) string {
	var b strings.Builder
	var last rune = -1
	run := 0
	for _, r := range s {
		if r == last {
			run++
		} else {
			last, run = r, 1
		}
		if run <= keep {
			b.WriteRune(r)
		}
	}
	return b.String()
}
