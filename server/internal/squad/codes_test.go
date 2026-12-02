package squad

import (
	"go/ast"
	"go/parser"
	"go/token"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"testing"
)

// Les codes de MatchError du serveur sont exactement ceux du tableau de docs/rpc.md,
// section « Erreurs de match » (ADR 0008, point 1) : constantes Err* du paquet, et aucun
// code écrit en littéral dans un appel à fail.
func TestMatchErrorCodesAreThoseOfTheContract(t *testing.T) {
	doc, err := os.ReadFile(filepath.Join("..", "..", "..", "docs", "rpc.md"))
	if err != nil {
		t.Fatal(err)
	}
	_, section, _ := strings.Cut(string(doc), "## Erreurs de match")
	section, _, _ = strings.Cut(section, "\n## ")
	var want []string
	for _, m := range regexp.MustCompile("(?m)^\\| `([A-Z_]+)` \\|").FindAllStringSubmatch(section, -1) {
		want = append(want, m[1])
	}
	files, err := filepath.Glob("*.go")
	if err != nil {
		t.Fatal(err)
	}
	var got []string
	fset := token.NewFileSet()
	for _, name := range files {
		if strings.HasSuffix(name, "_test.go") {
			continue
		}
		file, err := parser.ParseFile(fset, name, nil, 0)
		if err != nil {
			t.Fatal(err)
		}
		ast.Inspect(file, func(n ast.Node) bool {
			switch n := n.(type) {
			case *ast.ValueSpec:
				for i, ident := range n.Names {
					if i >= len(n.Values) {
						break
					}
					if lit, ok := n.Values[i].(*ast.BasicLit); ok && strings.HasPrefix(ident.Name, "Err") {
						value, _ := strconv.Unquote(lit.Value)
						got = append(got, value)
					}
				}
			case *ast.CallExpr:
				if fn, ok := n.Fun.(*ast.SelectorExpr); ok && fn.Sel.Name == "fail" && len(n.Args) > 1 {
					if _, literal := n.Args[1].(*ast.BasicLit); literal {
						t.Errorf("%s : code de MatchError écrit en littéral", fset.Position(n.Pos()))
					}
				}
			}
			return true
		})
	}
	slices.Sort(want)
	slices.Sort(got)
	if len(want) < 10 || !slices.Equal(got, want) {
		t.Errorf("codes du serveur %v\ncodes de docs/rpc.md %v", got, want)
	}
}
