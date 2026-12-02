package pseudonym

import (
	"errors"
	"strings"
	"testing"
)

func TestCheckAcceptsAndNormalizes(t *testing.T) {
	for in, want := range map[string]string{
		"Pseudo":               "Pseudo",
		"  Zoé   la  Rouge ":   "Zoé la Rouge",
		"Zoe\u0301":            "Zoé", // e + accent combinant : NFC
		"Ana":                  "Ana",
		"Joueur_42":            "Joueur_42",
		"Jean-Luc O'Neil":      "Jean-Luc O'Neil",
		"Conan":                "Conan", // « =con » : mot entier seulement
		"Computer":             "Computer",
		"Scunthorpe":           "Scunthorpe",
		"Niger":                "Niger", // « !nigger » : doublées gardées
		"Badminton":            "Badminton",
		"Œdipe":                "Œdipe",
		"abcdefghijklmnopqrst": "abcdefghijklmnopqrst",
		"":                     "",
		"   ":                  "",
		"Ünïcödé Ñame":         "Ünïcödé Ñame",
		"Pédro 7":              "Pédro 7",
		"Pseudo\t1":            "Pseudo 1",
	} {
		got, err := Check(in)
		if err != nil || got != want {
			t.Errorf("Check(%q) = %q, %v ; attendu %q", in, got, err, want)
		}
	}
}

func TestCheckLength(t *testing.T) {
	for _, in := range []string{"ab", " a  ", strings.Repeat("é", 21), "Ab" + strings.Repeat("c", 19), "Grand Merlin l'Ancien."} {
		if _, err := Check(in); !errors.Is(err, ErrLength) {
			t.Errorf("Check(%q) : %v, attendu ErrLength", in, err)
		}
	}
	for _, in := range []string{"abc", " a b ", strings.Repeat("é", 20)} {
		if _, err := Check(in); err != nil {
			t.Errorf("Check(%q) : %v, attendu admis", in, err)
		}
	}
}

func TestCheckCharacters(t *testing.T) {
	for _, in := range []string{
		"Robot🤖", "a\u200bdmin", "Админ", "名前です", "abc\x00", "<script>", "a@b.fr",
		"Zoe\u0301\u0301", "123", "-_.", "x\xff\xfey",
	} {
		if _, err := Check(in); !errors.Is(err, ErrCharacters) {
			t.Errorf("Check(%q) : %v, attendu ErrCharacters", in, err)
		}
	}
}

func TestCheckForbidden(t *testing.T) {
	for _, in := range []string{
		"Connard", "CONNARD", "le_connard_2", "c.o.n.n.a.r.d", "c0nn4rd", "Fuuuuck", "FuCk", "Gros con", "C.O.N",
		"con", "Admin", "ADMIN 1", "Unbot", "Enculé", "b4tard", "Bâtard", "Hitler88", "ni gger", "Moderateur", "Modérateur",
		"P.D", "le pd", "sale pute", "x nazi x",
	} {
		if _, err := Check(in); !errors.Is(err, ErrForbidden) {
			t.Errorf("Check(%q) : %v, attendu ErrForbidden", in, err)
		}
	}
}

// Chaque ligne de la liste est lue et refuse au moins le terme lui-même.
func TestEveryListedTermIsForbidden(t *testing.T) {
	count := 0
	for _, line := range strings.Split(bannedList, "\n") {
		line = strings.TrimSpace(line)
		if line == "" || strings.HasPrefix(line, "#") {
			continue
		}
		count++
		word := strings.TrimLeft(line, "=!")
		if len([]rune(word)) < MinLength {
			word = word + " " + word // trop court seul : refusé comme mot entier
		}
		if _, err := Check(word); !errors.Is(err, ErrForbidden) {
			t.Errorf("terme %q de banned.txt non refusé : %v", line, err)
		}
	}
	if count != len(banned) || count < 50 {
		t.Errorf("%d lignes, %d termes lus", count, len(banned))
	}
}
